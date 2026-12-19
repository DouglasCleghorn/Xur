using System.Net;
using System.Text.RegularExpressions;
using Tmds.DBus.Protocol;
using Xur.Domain;
using Fields = System.Collections.Generic.Dictionary<string,Tmds.DBus.Protocol.VariantValue>;

namespace Xur.Agent;

public sealed partial class NetworkSettings
{
    static string DeviceState(uint state) => state + " (" + (state switch
    {
        10 => "unmanaged", 20 => "unavailable", 30 => "disconnected", 40 => "connecting (prepare)",
        50 => "connecting (configuring)", 60 => "connecting (need authentication)", 70 => "connecting (getting IP configuration)",
        80 => "connecting (checking IP connectivity)", 90 => "connecting (starting secondary connections)",
        100 => "connected", 110 => "deactivating", 120 => "failed", _ => "unknown"
    }) + ")";

    static async Task<List<(string Path, Fields Device)>> Adapters(uint type)
    {
        var paths = await SystemBus.Call(Bus, BusPath, Bus, "GetDevices", static (m, _) => m.GetBodyReader().ReadArrayOfObjectPath());
        List<(string, Fields)> devices = [];
        foreach (var path in paths)
        {
            var fields = await SystemBus.GetAll(Bus, path.ToString(), Bus + ".Device");
            if (fields["DeviceType"].GetUInt32() == type && Regex.IsMatch(fields["Interface"].GetString(), @"^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,14}$"))
                devices.Add((path.ToString(), fields));
        }
        return devices;
    }

    internal static string[] Addresses(VariantValue data)
    {
        var addresses = new List<string>();
        for (int i = 0; i < data.Count; i++)
        {
            var address = data.GetItem(i).GetDictionary<string, VariantValue>();
            addresses.Add(address["address"].GetString() + "/" + address["prefix"].GetUInt32());
        }
        return addresses.ToArray();
    }

    static async Task<string[]> LiveAddresses(string path, string family) => path == "/" ? [] :
        Addresses(await SystemBus.Get(Bus, path, Bus + "." + family, "AddressData"));

    internal static IpConfiguration Configuration(Fields settings, bool ipv6)
    {
        string[] dns = [];
        if (settings.TryGetValue("dns-data", out var names)) dns = names.GetArray<string>();
        else if (settings.TryGetValue("dns", out var servers))
        {
            // The older IPv4 API stores each address as a network-order uint32.
            dns = Enumerable.Range(0, servers.Count).Select(i => new IPAddress(ipv6
                ? servers.GetItem(i).GetArray<byte>() : BitConverter.GetBytes(servers.GetItem(i).GetUInt32())).ToString()).ToArray();
        }
        if (!settings.ContainsKey("address-data") && settings.TryGetValue("addresses", out var legacy) && legacy.Count > 0)
            throw new NotSupportedException("Legacy address format");
        return new(settings["method"].GetString(), settings.TryGetValue("address-data", out var addresses) ? Addresses(addresses) : [],
            settings.TryGetValue("gateway", out var gateway) ? gateway.GetString() : "", dns);
    }

    internal static async Task<NetworkDevice[]> WiredDevices()
    {
        var devices = new List<NetworkDevice>();
        foreach (var (_, device) in await Adapters(1))
        {
            var v4 = await LiveAddresses(device["Ip4Config"].GetObjectPathAsString(), "IP4Config");
            var v6 = await LiveAddresses(device["Ip6Config"].GetObjectPathAsString(), "IP6Config");
            var active = device["ActiveConnection"].GetObjectPathAsString();
            string? uuid = null;
            var editable = true;
            IpConfiguration ipv4 = new(), ipv6 = new();
            if (active != "/")
            {
                var profile = await SystemBus.GetAll(Bus, active, Bus + ".Connection.Active");
                uuid = profile["Uuid"].GetString();
                var settings = await SystemBus.Call(Bus, profile["Connection"].GetObjectPathAsString(),
                    Bus + ".Settings.Connection", "GetSettings", static (m, _) =>
                    {
                        var reader = m.GetBodyReader();
                        var end = reader.ReadDictionaryStart();
                        Dictionary<string, Fields> groups = [];
                        while (reader.HasNext(end)) groups.Add(reader.ReadString(), reader.ReadDictionaryOfStringToVariantValue());
                        return groups;
                    });
                var connection = settings["connection"];
                if (!Guid.TryParse(uuid, out _) || connection["uuid"].GetString() != uuid)
                    throw new InvalidOperationException("Network profile changed during enumeration.");
                editable = !connection.ContainsKey("controller") && !connection.ContainsKey("master");
                ipv4 = Configuration(settings["ipv4"], false);
                ipv6 = Configuration(settings["ipv6"], true);
            }
            devices.Add(new(device["Interface"].GetString(), device["HwAddress"].GetString().ToUpperInvariant(),
                DeviceState(device["State"].GetUInt32()), [..v4, ..v6], uuid, ipv4, ipv6, editable));
        }
        return CheckDuplicates(devices);
    }

    async Task<WifiStatus> WirelessDevices()
    {
        var radio = await SystemBus.GetAll(Bus, BusPath, Bus);
        var adapters = new List<WifiAdapter>();
        foreach (var (path, device) in await Adapters(2))
        {
            if (!Regex.IsMatch(path, @"^/org/freedesktop/NetworkManager/Devices/\d+$")) continue;
            var mac = (await SystemBus.Get(Bus, path, Bus + ".Device.Wireless", "PermHwAddress")).GetString().ToUpperInvariant();
            if (!Regex.IsMatch(mac, @"^[0-9A-F:]{17}$")) continue;
            var active = device["ActiveConnection"].GetObjectPathAsString();
            var uuid = active == "/" ? null : (await SystemBus.Get(Bus, active, Bus + ".Connection.Active", "Uuid")).GetString();
            var name = device["Interface"].GetString();
            // Product and human-readable failure reasons are supplied by nmcli.
            string[] detail = [];
            try { detail = (await Nm("--escape","no","-g","GENERAL.PRODUCT,GENERAL.REASON","device","show",name)).Split('\n'); }
            catch (InvalidOperationException) { }
            adapters.Add(new(name, mac, DeviceState(device["State"].GetUInt32()), Guid.TryParse(uuid, out _) ? uuid : null, path,
                detail.ElementAtOrDefault(0) ?? "", device["Driver"].GetString(), device["FirmwareVersion"].GetString(),
                device["FirmwareMissing"].GetBool(), detail.ElementAtOrDefault(1) ?? ""));
        }
        return new(radio["WirelessEnabled"].GetBool(), adapters.Count > 0 && radio["WirelessHardwareEnabled"].GetBool(), adapters.ToArray());
    }
}
