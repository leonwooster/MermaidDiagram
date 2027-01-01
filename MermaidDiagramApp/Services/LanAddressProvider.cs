using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MermaidDiagramApp.Services
{
    /// <summary>One network adapter as seen by <see cref="LanAddressProvider"/> (injectable for tests).</summary>
    public sealed record LanInterfaceInfo(string Name, OperationalStatus Status, NetworkInterfaceType Type, IReadOnlyList<IPAddress> Addresses);

    /// <summary>
    /// Lists this machine's private IPv4 LAN addresses for the co-edit "Network" choice: adapters that
    /// are up, not loopback and not tunnels; addresses in 10/8, 172.16/12 or 192.168/16
    /// (<see cref="AiEndpointValidator.IsPrivateLanHost"/>). Never throws.
    /// </summary>
    public sealed class LanAddressProvider
    {
        private readonly Func<IEnumerable<LanInterfaceInfo>> _source;

        /// <summary>Reads the real adapters via <see cref="NetworkInterface.GetAllNetworkInterfaces"/>.</summary>
        public LanAddressProvider()
            : this(ReadSystemInterfaces)
        {
        }

        /// <summary>Uses an explicit adapter source (tests).</summary>
        public LanAddressProvider(Func<IEnumerable<LanInterfaceInfo>> source)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
        }

        /// <summary>Distinct private IPv4 addresses, sorted numerically.</summary>
        public IReadOnlyList<IPAddress> GetPrivateIPv4Addresses()
        {
            try
            {
                var result = new List<IPAddress>();
                foreach (var adapter in _source() ?? Enumerable.Empty<LanInterfaceInfo>())
                {
                    if (adapter == null || adapter.Status != OperationalStatus.Up) continue;
                    if (adapter.Type is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    foreach (var raw in adapter.Addresses ?? Array.Empty<IPAddress>())
                    {
                        if (raw == null) continue;
                        var address = raw.IsIPv4MappedToIPv6 ? raw.MapToIPv4() : raw;
                        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address)) continue;
                        if (!AiEndpointValidator.IsPrivateLanHost(address.ToString())) continue;
                        if (!result.Contains(address)) result.Add(address);
                    }
                }
                result.Sort((a, b) => ToUInt32(a).CompareTo(ToUInt32(b)));
                return result;
            }
            catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException or PlatformNotSupportedException or SocketException)
            {
                return Array.Empty<IPAddress>();
            }
        }

        private static uint ToUInt32(IPAddress address)
        {
            var b = address.GetAddressBytes();
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        private static IEnumerable<LanInterfaceInfo> ReadSystemInterfaces()
        {
            var list = new List<LanInterfaceInfo>();
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                IReadOnlyList<IPAddress> addresses;
                try
                {
                    addresses = adapter.GetIPProperties().UnicastAddresses.Select(u => u.Address).ToList();
                }
                catch (NetworkInformationException)
                {
                    continue;
                }
                list.Add(new LanInterfaceInfo(adapter.Name, adapter.OperationalStatus, adapter.NetworkInterfaceType, addresses));
            }
            return list;
        }
    }
}
