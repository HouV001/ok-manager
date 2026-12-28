using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ScriptManager.Core.Services.Phone;

/// <summary>Finds this PC's address in the user's private Tailscale network. Phones are only ever served there.</summary>
public static class TailscaleNetwork
{
    /// <summary>100.64.0.0/10, the range Tailscale gives its devices.</summary>
    public static bool Contains(IPAddress? address)
    {
        if (address is null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] == 100 && (bytes[1] & 0xC0) == 64;
    }

    /// <summary>
    /// The address on Tailscale's own network adapter, or null when it is not installed or not connected. The adapter
    /// is checked too, because some providers use the same range for their customers.
    /// </summary>
    public static IPAddress? FindLocalAddress()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                    (n.Name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) ||
                     n.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .FirstOrDefault(Contains);
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }
}
