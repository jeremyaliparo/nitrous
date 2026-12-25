using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32.SafeHandles;
using Nitrous.Diagnostics;

namespace Nitrous.Helpers;

internal enum PowerResumeKind
{
    Unknown,
    Sleep,
    Hibernation
}

/// <summary>
/// One-shot Windows Event Log query (no polling, no child process) to distinguish S4 hibernation
/// from S3 sleep when <c>SystemEvents.PowerModeChanged</c> raises <c>PowerModes.Resume</c>.
/// </summary>
internal static partial class PowerResumeDetector
{
    private const string SystemChannel = "System";
    private const string PowerTroubleshooterQuery =
        "*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1]]";

    private const uint EvtQueryChannelPath = 0x1u;
    private const uint EvtQueryReverseDirection = 0x200u;
    private const uint EvtRenderEventXml = 0x1u;
    private const uint EvtNextTimeoutMs = 2000u;
    private const int ErrorInsufficientBuffer = 122;
    private const uint MaxXmlBytes = 65536u;

    private static readonly TimeSpan DefaultMaxSkew = TimeSpan.FromMinutes(2);

    /// <summary>Classifies the resume that just occurred at <paramref name="resumeUtc"/>.</summary>
    internal static PowerResumeKind DetectLastResume(DateTime resumeUtc) =>
        ClassifyPowerTroubleshooterXml(ReadLatestPowerTroubleshooterXml(), resumeUtc, DefaultMaxSkew);

    /// <summary>
    /// Reads the newest <c>Microsoft-Windows-Power-Troubleshooter</c> Event ID 1 XML from the
    /// System channel via <c>wevtapi.dll</c>. Returns <c>null</c> if unavailable or on error.
    /// </summary>
    internal static string? ReadLatestPowerTroubleshooterXml()
    {
        try
        {
            using var resultSet = EvtQuery(
                IntPtr.Zero,
                SystemChannel,
                PowerTroubleshooterQuery,
                EvtQueryChannelPath | EvtQueryReverseDirection);
            if (resultSet.IsInvalid)
                return null;

            if (!EvtNext(resultSet, 1u, out var rawEvent, EvtNextTimeoutMs, 0u, out var returned) ||
                returned != 1u || rawEvent == IntPtr.Zero)
                return null;

            using var eventHandle = new SafeEventHandle(rawEvent);

            var ok = EvtRender(IntPtr.Zero, eventHandle, EvtRenderEventXml, 0u, null, out var bytesNeeded, out _);
            if (ok || Marshal.GetLastPInvokeError() != ErrorInsufficientBuffer)
                return null;

            if (bytesNeeded == 0u || bytesNeeded > MaxXmlBytes)
                return null;

            var buffer = new byte[bytesNeeded];
            if (!EvtRender(IntPtr.Zero, eventHandle, EvtRenderEventXml, (uint)buffer.Length, buffer, out var bytesUsed, out _))
                return null;

            var count = (int)Math.Min(bytesUsed, (uint)buffer.Length) & ~1;
            return Encoding.Unicode.GetString(buffer, 0, count).TrimEnd('\0');
        }
        catch (Exception ex)
        {
            Logger.Warn("Power: failed to query Power-Troubleshooter resume event.", ex);
            return null;
        }
    }

    /// <summary>
    /// Pure XML classifier for <c>Microsoft-Windows-Power-Troubleshooter</c> Event ID 1.
    /// Matches elements by <c>LocalName</c> because Windows Event XML declares a default namespace.
    /// </summary>
    internal static PowerResumeKind ClassifyPowerTroubleshooterXml(string? xml, DateTime resumeUtc, TimeSpan maxSkew)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return PowerResumeKind.Unknown;

        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return PowerResumeKind.Unknown;
        }

        var timestampText = GetDataValue(doc, "WakeTime");
        if (string.IsNullOrWhiteSpace(timestampText))
        {
            timestampText = doc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "TimeCreated")
                ?.Attribute("SystemTime")?.Value;
        }

        if (string.IsNullOrWhiteSpace(timestampText) ||
            !DateTime.TryParse(
                timestampText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out var eventUtc))
        {
            return PowerResumeKind.Unknown;
        }

        var targetUtc = resumeUtc.Kind == DateTimeKind.Utc ? resumeUtc : resumeUtc.ToUniversalTime();
        if (Math.Abs((eventUtc - targetUtc).TotalSeconds) > maxSkew.TotalSeconds)
            return PowerResumeKind.Unknown;

        if (TryGetDataInt(doc, "HiberReadDuration", out var hiberRead) && hiberRead > 0)
            return PowerResumeKind.Hibernation;

        if (TryGetDataInt(doc, "EffectiveState", out var effectiveState))
        {
            return effectiveState switch
            {
                5 => PowerResumeKind.Hibernation,
                2 or 3 or 4 => PowerResumeKind.Sleep,
                _ => PowerResumeKind.Unknown
            };
        }

        if (TryGetDataInt(doc, "TargetState", out var targetState))
        {
            return targetState switch
            {
                5 => PowerResumeKind.Hibernation,
                2 or 3 or 4 => PowerResumeKind.Sleep,
                _ => PowerResumeKind.Unknown
            };
        }

        return PowerResumeKind.Unknown;
    }

    private static string? GetDataValue(XDocument doc, string name) =>
        doc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "Data" &&
                                 string.Equals((string?)e.Attribute("Name"), name, StringComparison.Ordinal))
            ?.Value;

    private static bool TryGetDataInt(XDocument doc, string name, out int value)
    {
        var raw = GetDataValue(doc, name);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private sealed class SafeEventHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        // Required by LibraryImport SafeHandleMarshaller for EvtQuery return values.
        public SafeEventHandle() : base(ownsHandle: true) { }

        public SafeEventHandle(IntPtr existingHandle) : base(ownsHandle: true)
        {
            SetHandle(existingHandle);
        }

        protected override bool ReleaseHandle() => EvtClose(handle);
    }

    [LibraryImport("wevtapi.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeEventHandle EvtQuery(
        IntPtr session,
        string path,
        string query,
        uint flags);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtNext(
        SafeEventHandle resultSet,
        uint eventsSize,
        out IntPtr eventHandle,
        uint timeout,
        uint flags,
        out uint returned);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtRender(
        IntPtr context,
        SafeEventHandle fragment,
        uint flags,
        uint bufferSize,
        byte[]? buffer,
        out uint bufferUsed,
        out uint propertyCount);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtClose(IntPtr obj);
}
