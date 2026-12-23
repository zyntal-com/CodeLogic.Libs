using System.Text.RegularExpressions;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.Zigbee.Core;

/// <summary>The code on the label of a device, with which it joins safely.</summary>
/// <remarks>The forms are ported from zigbee-herdsman <c>controller/helpers/installCodes.ts</c>.</remarks>
public static partial class InstallCode
{
    /// <summary>Reads the text of a QR code, or an address and a code with "|" between them.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The device, and the key that it joins with.</returns>
    public static Result<(IeeeAddress Device, byte[] Key)> Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.Trim();
        // Ubisys, Danfoss, Inovelli, Ledvance; Aqara; Innr, Müller-Licht, frient; Philips Hue, which has the code first.
        var (address, code) = Usual().Match(text) is { Success: true } u ? (u.Groups[1].Value, u.Groups[2].Value)
            : Hue().Match(text) is { Success: true } h ? (h.Groups[2].Value, h.Groups[1].Value)
            // The long form of Zigbee itself: the address and the code are at the end.
            : text.Length is 95 or 91 && text.Length - (text.Length == 95 ? 36 : 32) is var at ? (text.Substring(at - 19, 16), text[at..]) : ("", "");
        if (!IeeeAddress.TryParse(address, out var device)) return Error.Validation(ZigbeeErrors.InstallCodeInvalid, "This is no install code that is known here. It needs the address of the device and the code, with | between them.");
        var key = ZigbeeCrypto.InstallCodeKey(code);
        return key.IsFailure ? key.Error! : (device, key.Value!);
    }

    [GeneratedRegex(@"(?:Z:|\$A:|^\|?)([A-Fa-f0-9]{16})(?:\$I:|\|)([A-Fa-f0-9]+)")] private static partial Regex Usual();
    [GeneratedRegex("^HUE:Z:([A-Fa-f0-9]+) M:([A-Fa-f0-9]{16})")] private static partial Regex Hue();
}
