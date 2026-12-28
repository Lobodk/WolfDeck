using System.Buffers.Binary;
using System.Net;

namespace WolfDeck.Transport;

public sealed class PrivateEndpoint
{
    public const int SessionPort = 47439;
    public const int PairingPort = 47440;
    public const int DiscoveryPort = 47441;
    private readonly uint mask;
    private readonly uint subnet;
    private readonly Func<bool> stillApproved;
    public IPAddress Address { get; }
    public int Prefix { get; }
    public string Subnet => $"{subnet >> 24}.{(subnet >> 16) & 255}.{(subnet >> 8) & 255}.{subnet & 255}/{Prefix}";

    public PrivateEndpoint(IPAddress address, int prefix, Func<bool> stillApproved)
    {
        var value = IPv4(address);
        var minimum = (value >> 24) == 10 ? 8 :
            (value >> 20) == 0xAC1 ? 12 : (value >> 16) == 0xC0A8 ? 16 : 33;
        if (prefix < minimum || prefix > 30)
            throw new ArgumentException("Expected an RFC1918 subnet.");
        Address = address;
        Prefix = prefix;
        this.stillApproved = stillApproved;
        mask = uint.MaxValue << (32 - prefix);
        subnet = value & mask;
        if (value == subnet || value == (subnet | ~mask))
            throw new ArgumentException("Expected a unicast interface address.");
    }

    public bool IsAvailable => stillApproved();
    public bool SameSubnet(PrivateEndpoint other) => Prefix == other.Prefix && subnet == other.subnet;

    public bool Allows(IPAddress? local, IPAddress? remote)
    {
        if (!Address.Equals(local) || remote?.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            return false;
        var value = IPv4(remote);
        return (value & mask) == subnet && value != subnet && value != (subnet | ~mask) && IsAvailable;
    }

    private static uint IPv4(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 4 ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : throw new ArgumentException("IPv4 required.");
    }
}
