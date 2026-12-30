using System.Net;
using System.Net.Sockets;

namespace BuyAndCook.Web.Import;

/// <summary>Whether an address belongs to the public internet. Anything doubtful does not.</summary>
internal static class PublicAddress
{
    private static readonly IPNetwork[] SpecialV4 = Parse(
        "0.0.0.0/8",        // "this network"
        "10.0.0.0/8",       // private
        "100.64.0.0/10",    // carrier-grade NAT
        "127.0.0.0/8",      // loopback
        "169.254.0.0/16",   // link-local, cloud metadata
        "172.16.0.0/12",    // private
        "192.0.0.0/24",     // IETF protocol assignments
        "192.0.2.0/24",     // documentation
        "192.88.99.0/24",   // 6to4 relay
        "192.168.0.0/16",   // private
        "198.18.0.0/15",    // benchmarking
        "198.51.100.0/24",  // documentation
        "203.0.113.0/24",   // documentation
        "224.0.0.0/4",      // multicast
        "240.0.0.0/4");     // reserved, broadcast

    // Everything outside global unicast is refused: ::/96, NAT64, unique local, link-local, multicast.
    private static readonly IPNetwork GlobalUnicastV6 = IPNetwork.Parse("2000::/3");

    private static readonly IPNetwork[] SpecialV6 = Parse(
        "2001::/23",        // IETF protocol assignments: Teredo, benchmarking, ORCHID
        "2001:db8::/32",    // documentation
        "2002::/16",        // 6to4
        "3fff::/20");       // documentation

    public static bool Contains(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => !SpecialV4.Any(network => network.Contains(address)),
            AddressFamily.InterNetworkV6 => GlobalUnicastV6.Contains(address) && !SpecialV6.Any(network => network.Contains(address)),
            _ => false
        };
    }

    private static IPNetwork[] Parse(params string[] networks) => networks.Select(network => IPNetwork.Parse(network)).ToArray();
}
