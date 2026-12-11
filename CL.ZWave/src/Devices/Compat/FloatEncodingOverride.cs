using CL.ZWave.Cc;

namespace CL.ZWave.Devices.Compat;

/// <summary>
/// Sends numbers in the one encoding a device accepts (<see cref="DeviceCompat.FloatEncoding"/>; zwave-js
/// <c>overrideFloatEncoding</c>), e.g. thermostats that ignore a setpoint of "21" unless it is sent as "21.0" in two bytes.
/// </summary>
public static class FloatEncodingOverride
{
    /// <summary>Applies the encoding to an outgoing command that carries such a number; other commands are left alone.</summary>
    /// <param name="command">The command about to be sent.</param>
    /// <param name="encoding">The encoding from the device file.</param>
    public static void Apply(CommandClass command, FloatEncoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        if (command is not IFloatEncoded encoded) return;
        if (encoding.Precision is { } p) encoded.Precision = p;
        if (encoding.Size is { } s) encoded.Size = s;
    }
}
