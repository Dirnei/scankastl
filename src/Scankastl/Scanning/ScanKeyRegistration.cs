using System.Net;
using System.Text;

namespace Scankastl.Scanning;

/// <summary>
/// Messages of Brother's undocumented "Scan to PC" protocol, learned from the open-source project openskey. The station
/// registers itself with an SNMP request, and the scanner then lists it as a destination and reports button presses.
/// </summary>
public static class ScanKeyRegistration
{
    public const string StationName = "Scankastl";
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(6);

    // SNMP: 1.3.6.1.4.1.2435.2.3.9.2.11.1.1.0
    private static readonly byte[] ObjectId =
        [0x06, 0x0F, 0x2B, 0x06, 0x01, 0x04, 0x01, 0x93, 0x03, 0x02, 0x03, 0x09, 0x02, 0x0B, 0x01, 0x01, 0x00];

    private static readonly (string Function, int Number)[] Functions = [("IMAGE", 1), ("OCR", 3), ("EMAIL", 2), ("FILE", 5)];

    /// <summary>An SNMPv1 set request that offers the station for every kind of scan the scanner may be set to.</summary>
    public static byte[] CreateRequest(IPAddress station, int port, byte requestId)
    {
        var bindings = Functions.SelectMany(f => Block(0x30, [.. ObjectId, .. Block(0x04, Encoding.ASCII.GetBytes(
            $"TYPE=BR;BUTTON=SCAN;USER=\"{StationName}\";FUNC={f.Function};HOST={station}:{port};APPNUM={f.Number};"
            + $"DURATION={Lease.TotalSeconds:0};BRID=;"))])).ToArray();
        byte[] request = [0x02, 0x01, (byte)(requestId & 0x7F), 0x02, 0x01, 0x00, 0x02, 0x01, 0x00, .. Block(0x30, bindings)];
        return Block(0x30, [0x02, 0x01, 0x00, .. Block(0x04, "internal"u8.ToArray()), .. Block(0xA3, request)]);
    }

    public static bool IsButtonMessage(ReadOnlySpan<byte> message) => message.IndexOf("BUTTON=SCAN;"u8) >= 0;

    private static byte[] Block(byte type, byte[] content) => content.Length switch
    {
        < 0x80 => [type, (byte)content.Length, .. content],
        < 0x100 => [type, 0x81, (byte)content.Length, .. content],
        _ => [type, 0x82, (byte)(content.Length >> 8), (byte)content.Length, .. content]
    };
}
