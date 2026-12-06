using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace SoundCity.Core;

public sealed record BluetoothActionResult(bool Success, string Message);
public sealed record HandsFreeState(bool Available, bool Enabled, string Message);

/// <summary>
/// Pure user-mode Windows Bluetooth audio controls:
/// one-click connect/disconnect via Core Audio KSPROPSETID_BtAudio and
/// Hands-Free telephony (HFP) profile toggle via bthprops.cpl.
/// </summary>
public static class BluetoothAudioControl
{
    private const uint ErrorSuccess = 0;
    private const uint ErrorMoreData = 234;
    private const uint BluetoothServiceDisable = 0;
    private const uint BluetoothServiceEnable = 1;
    private const uint KsPropertyTypeGet = 1;
    private const uint KsPropertyOneShotReconnect = 0;
    private const uint KsPropertyOneShotDisconnect = 1;

    private static readonly Guid HandsFreeProfile = new("0000111E-0000-1000-8000-00805F9B34FB");
    private static readonly Guid AdvancedAudioSink = new("0000110B-0000-1000-8000-00805F9B34FB");
    private static readonly Guid BtAudioPropertySet = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");
    private static readonly PropertyKey FriendlyNameKey = new() { Format = new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
    private static readonly PropertyKey ContainerIdKey = new() { Format = new("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), Id = 2 };

    public static async Task<BluetoothActionResult> ConnectAsync(Headphone headphone, CancellationToken cancellationToken = default)
        => await InvokeAudioTriggerAsync(headphone, KsPropertyOneShotReconnect, "connect", cancellationToken);

    public static async Task<BluetoothActionResult> DisconnectAsync(Headphone headphone, CancellationToken cancellationToken = default)
        => await InvokeAudioTriggerAsync(headphone, KsPropertyOneShotDisconnect, "disconnect", cancellationToken);

    public static HandsFreeState ReadHandsFreeState(ulong bluetoothAddress)
    {
        if (bluetoothAddress is 0 or > 0xFFFFFFFFFFFF)
            return new(false, false, "Bluetooth address is invalid.");

        return WithDevice(
            bluetoothAddress,
            (radio, info) =>
            {
                var services = EnumerateServices(radio, ref info, out var error);
                return services is null
                    ? new HandsFreeState(false, false, $"Windows could not read Bluetooth services (error {error}).")
                    : new HandsFreeState(true, services.Contains(HandsFreeProfile), "Hands-Free telephony state read from Windows.");
            },
            new HandsFreeState(false, false, "Windows could not locate this headphone on a Bluetooth radio."));
    }

    public static async Task<BluetoothActionResult> SetHandsFreeAsync(Headphone headphone, bool enabled, CancellationToken cancellationToken = default)
    {
        var current = await Task.Run(() => ReadHandsFreeState(headphone.BluetoothAddress), cancellationToken);
        if (!current.Available) return new(false, current.Message);
        if (current.Enabled == enabled)
            return new(true, enabled ? "Hands-Free telephony is already enabled." : "Hands-Free telephony is already disabled.");

        var setResult = await Task.Run(() => WithDevice(
            headphone.BluetoothAddress,
            (radio, info) =>
            {
                var service = HandsFreeProfile;
                var error = NativeMethods.BluetoothSetServiceState(
                    radio, ref info, ref service, enabled ? BluetoothServiceEnable : BluetoothServiceDisable);
                return error == ErrorSuccess
                    ? new BluetoothActionResult(true, "Updated Bluetooth Hands-Free service.")
                    : new BluetoothActionResult(false, $"Windows rejected the Hands-Free change (error {error}).");
            },
            new BluetoothActionResult(false, "Windows could not locate this headphone on a Bluetooth radio.")), cancellationToken);

        var verified = await Task.Run(() => ReadHandsFreeState(headphone.BluetoothAddress), cancellationToken);
        if (!setResult.Success && !(verified.Available && verified.Enabled == enabled))
            return setResult;
        if (!verified.Available || verified.Enabled != enabled)
            return new(false, "Windows did not retain the Hands-Free telephony change.");

        if (!headphone.Connected)
            return new(true, enabled
                ? "Hands-Free telephony enabled. It will take effect when you connect."
                : "Hands-Free telephony disabled. Stereo audio will stay locked when you connect.");

        // Cycle A2DP and trigger reconnect so Windows applies the service change cleanly.
        var cycle = await Task.Run(() => RestartStereoProfile(headphone.BluetoothAddress), cancellationToken);
        if (!cycle.Success)
            return new(true, (enabled ? "Hands-Free enabled" : "Hands-Free disabled") + " — reconnect your headphones if audio paused.");

        await Task.Delay(650, cancellationToken);
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var reconnect = await ConnectAsync(headphone, cancellationToken);
            if (reconnect.Success)
                return new(true, enabled
                    ? "Hands-Free telephony enabled and audio reconnected."
                    : "Hands-Free telephony disabled — stereo audio reconnected.");
            await Task.Delay(450, cancellationToken);
        }

        return new(true, enabled
            ? "Hands-Free telephony enabled. Press Connect if audio did not resume automatically."
            : "Hands-Free telephony disabled. Press Connect if audio did not resume automatically.");
    }

    private static BluetoothActionResult RestartStereoProfile(ulong bluetoothAddress)
    {
        return WithDevice(
            bluetoothAddress,
            (radio, info) =>
            {
                var services = EnumerateServices(radio, ref info, out var readError);
                if (services is null)
                    return new BluetoothActionResult(false, $"Could not read Bluetooth profiles (error {readError}).");
                if (!services.Contains(AdvancedAudioSink))
                    return new BluetoothActionResult(false, "Stereo audio profile was not installed.");

                var sink = AdvancedAudioSink;
                var offError = NativeMethods.BluetoothSetServiceState(radio, ref info, ref sink, BluetoothServiceDisable);
                if (offError != ErrorSuccess)
                    return new BluetoothActionResult(false, $"Could not cycle stereo audio profile (error {offError}).");

                Thread.Sleep(450);
                uint onError = 0;
                for (var i = 0; i < 3; i++)
                {
                    onError = NativeMethods.BluetoothSetServiceState(radio, ref info, ref sink, BluetoothServiceEnable);
                    if (onError == ErrorSuccess) break;
                    Thread.Sleep(250);
                }

                return onError == ErrorSuccess
                    ? new BluetoothActionResult(true, "Stereo audio profile restarted.")
                    : new BluetoothActionResult(false, $"Could not restore stereo audio profile (error {onError}).");
            },
            new BluetoothActionResult(false, "Bluetooth radio not found."));
    }

    private static async Task<BluetoothActionResult> InvokeAudioTriggerAsync(
        Headphone headphone,
        uint propertyId,
        string verb,
        CancellationToken cancellationToken)
    {
        var containerId = await FindContainerIdAsync(headphone, cancellationToken);
        return await Task.Run(() =>
        {
            try
            {
                var controls = FindBluetoothAudioControls(containerId, headphone);
                if (controls.Count == 0)
                    return new BluetoothActionResult(false, $"Windows did not expose a Bluetooth audio profile to {verb} {headphone.Name}.");

                var accepted = 0;
                try
                {
                    foreach (var control in controls)
                    {
                        var property = new KsProperty(BtAudioPropertySet, propertyId, KsPropertyTypeGet);
                        if (control.KsProperty(ref property, (uint)Marshal.SizeOf<KsProperty>(), IntPtr.Zero, 0, out _) >= 0)
                            accepted++;
                    }
                }
                finally
                {
                    foreach (var control in controls) Release(control);
                }

                return accepted > 0
                    ? new BluetoothActionResult(true, verb == "connect"
                        ? $"Requested Windows to connect {headphone.Profile.Name}."
                        : $"Requested Windows to disconnect {headphone.Profile.Name}.")
                    : new BluetoothActionResult(false, $"Windows declined the Bluetooth {verb} request.");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return new BluetoothActionResult(false, $"Could not {verb} Bluetooth audio: {ex.Message}");
            }
        }, cancellationToken);
    }

    private static async Task<Guid?> FindContainerIdAsync(Headphone headphone, CancellationToken cancellationToken)
    {
        try
        {
            var devices = await DeviceInformation.FindAllAsync(
                BluetoothDevice.GetDeviceSelectorFromPairingState(true),
                new[] { "System.Devices.Aep.DeviceAddress", "System.Devices.Aep.ContainerId", "System.Devices.ContainerId" },
                DeviceInformationKind.AssociationEndpoint).AsTask(cancellationToken);

            foreach (var info in devices)
            {
                if (!info.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out var rawAddr)) continue;
                var addrText = rawAddr?.ToString()?.Replace(":", "").Replace("-", "");
                if (!ulong.TryParse(addrText, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                    || parsed != headphone.BluetoothAddress) continue;

                foreach (var key in new[] { "System.Devices.Aep.ContainerId", "System.Devices.ContainerId" })
                {
                    if (!info.Properties.TryGetValue(key, out var raw) || raw is null) continue;
                    if (raw is Guid g && g != Guid.Empty) return g;
                    if (Guid.TryParse(raw.ToString(), out var parsedGuid) && parsedGuid != Guid.Empty) return parsedGuid;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // Fall back to endpoint name matching below.
        }
        return null;
    }

    private static List<IKsControl> FindBluetoothAudioControls(Guid? containerId, Headphone headphone)
    {
        var results = new List<IKsControl>();
        var seenDeviceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        IMMDeviceCollection? collection = null;
        try
        {
            // eAll (2), DEVICE_STATEMASK_ALL (0x0F) so disconnected endpoints can be reconnected.
            if (enumerator.EnumAudioEndpoints(2, 0x0F, out collection) < 0 || collection is null) return results;
            if (collection.GetCount(out var count) < 0) return results;

            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var endpoint) < 0 || endpoint is null) continue;
                IPropertyStore? store = null;
                IDeviceTopology? topology = null;
                try
                {
                    if (endpoint.OpenPropertyStore(0, out store) < 0 || store is null) continue;
                    var matched = false;
                    if (containerId is { } targetContainer && TryReadContainerId(store, out var endpointContainer))
                        matched = endpointContainer == targetContainer;
                    if (!matched && TryReadStringProperty(store, FriendlyNameKey, out var friendlyName))
                        matched = WindowsAudio.Matches(friendlyName, headphone);
                    if (!matched) continue;

                    var topologyIid = typeof(IDeviceTopology).GUID;
                    if (endpoint.Activate(ref topologyIid, 23, IntPtr.Zero, out var topoObj) < 0 || topoObj is not IDeviceTopology topo)
                        continue;
                    topology = topo;

                    if (topology.GetConnectorCount(out var connectorCount) < 0) continue;
                    for (uint c = 0; c < connectorCount; c++)
                    {
                        if (topology.GetConnector(c, out var connector) < 0 || connector is null) continue;
                        try
                        {
                            if (connector.GetDeviceIdConnectedTo(out var bthDeviceId) < 0 || string.IsNullOrWhiteSpace(bthDeviceId))
                                continue;
                            if (!bthDeviceId.StartsWith(@"{2}.\\?\bth", StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (!seenDeviceIds.Add(bthDeviceId)) continue;

                            if (enumerator.GetDevice(bthDeviceId, out var bthEndpoint) < 0 || bthEndpoint is null) continue;
                            try
                            {
                                var ksIid = typeof(IKsControl).GUID;
                                if (bthEndpoint.Activate(ref ksIid, 23, IntPtr.Zero, out var ksObj) >= 0 && ksObj is IKsControl ks)
                                    results.Add(ks);
                            }
                            finally { Release(bthEndpoint); }
                        }
                        finally { Release(connector); }
                    }
                }
                finally
                {
                    Release(topology);
                    Release(store);
                    Release(endpoint);
                }
            }
        }
        finally
        {
            Release(collection);
            Release(enumerator);
        }
        return results;
    }

    private static bool TryReadContainerId(IPropertyStore store, out Guid containerId)
    {
        containerId = Guid.Empty;
        var key = ContainerIdKey;
        if (store.GetValue(ref key, out var value) < 0) return false;
        try
        {
            if (value.Type == 31 && value.Pointer != IntPtr.Zero)
                return Guid.TryParse(Marshal.PtrToStringUni(value.Pointer), out containerId) && containerId != Guid.Empty;
            if (value.Type == 72 && value.Pointer != IntPtr.Zero)
            {
                containerId = Marshal.PtrToStructure<Guid>(value.Pointer);
                return containerId != Guid.Empty;
            }
            return false;
        }
        finally { PropVariantClear(ref value); }
    }

    private static bool TryReadStringProperty(IPropertyStore store, PropertyKey key, out string text)
    {
        text = string.Empty;
        if (store.GetValue(ref key, out var value) < 0) return false;
        try
        {
            if (value.Type == 31 && value.Pointer != IntPtr.Zero)
            {
                text = Marshal.PtrToStringUni(value.Pointer) ?? string.Empty;
                return text.Length > 0;
            }
            return false;
        }
        finally { PropVariantClear(ref value); }
    }

    private static HashSet<Guid>? EnumerateServices(nint radio, ref BluetoothDeviceInfo info, out uint error)
    {
        uint count = 0;
        error = NativeMethods.BluetoothEnumerateInstalledServices(radio, ref info, ref count, null);
        if (error is not (ErrorSuccess or ErrorMoreData)) return null;
        if (count == 0) return [];
        var services = new Guid[count];
        error = NativeMethods.BluetoothEnumerateInstalledServices(radio, ref info, ref count, services);
        return error == ErrorSuccess ? services.Take((int)count).ToHashSet() : null;
    }

    private static TResult WithDevice<TResult>(ulong address, Func<nint, BluetoothDeviceInfo, TResult> action, TResult notFound)
    {
        var parameters = new BluetoothFindRadioParams { Size = (uint)Marshal.SizeOf<BluetoothFindRadioParams>() };
        var findHandle = NativeMethods.BluetoothFindFirstRadio(ref parameters, out var radio);
        if (findHandle == nint.Zero) return notFound;
        try
        {
            do
            {
                try
                {
                    var info = BluetoothDeviceInfo.Create(address);
                    if (NativeMethods.BluetoothGetDeviceInfo(radio, ref info) == ErrorSuccess)
                        return action(radio, info);
                }
                finally
                {
                    if (radio != nint.Zero) NativeMethods.CloseHandle(radio);
                }
            } while (NativeMethods.BluetoothFindNextRadio(findHandle, out radio));
        }
        finally
        {
            NativeMethods.BluetoothFindRadioClose(findHandle);
        }
        return notFound;
    }

    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVariant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Pointer; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KsProperty(Guid set, uint identifier, uint flags)
    {
        public Guid Set = set;
        public uint Identifier = identifier;
        public uint Flags = flags;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint state, out IMMDeviceCollection collection);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr callback);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr callback);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }
    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceTopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector connector);
        [PreserveSig] int GetSubunitCount(out uint count);
        [PreserveSig] int GetSubunit(uint index, out IntPtr subunit);
        [PreserveSig] int GetPartById(uint id, out IntPtr part);
        [PreserveSig] int GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string deviceId);
        [PreserveSig] int GetSignalPath(IntPtr from, IntPtr to, [MarshalAs(UnmanagedType.Bool)] bool rejectMixedPaths, out IntPtr parts);
    }
    [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnector
    {
        [PreserveSig] int GetType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ConnectTo(IConnector connectTo);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool connected);
        [PreserveSig] int GetConnectedTo(out IConnector connectedTo);
        [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsControl
    {
        [PreserveSig] int KsProperty([In] ref KsProperty property, uint propertyLength, IntPtr propertyData, uint dataLength, out uint bytesReturned);
        [PreserveSig] int KsMethod([In] ref KsProperty method, uint methodLength, IntPtr methodData, uint dataLength, out uint bytesReturned);
        [PreserveSig] int KsEvent([In] ref KsProperty eventProperty, uint eventLength, IntPtr eventData, uint dataLength, out uint bytesReturned);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BluetoothFindRadioParams { public uint Size; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BluetoothDeviceInfo
    {
        public uint Size;
        public ulong Address;
        public uint ClassOfDevice;
        [MarshalAs(UnmanagedType.Bool)] public bool Connected;
        [MarshalAs(UnmanagedType.Bool)] public bool Remembered;
        [MarshalAs(UnmanagedType.Bool)] public bool Authenticated;
        public SystemTime LastSeen;
        public SystemTime LastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;

        public static BluetoothDeviceInfo Create(ulong address) => new()
        {
            Size = (uint)Marshal.SizeOf<BluetoothDeviceInfo>(),
            Address = address,
            Name = string.Empty
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTime
    {
        public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
    }

    private static class NativeMethods
    {
        [DllImport("bthprops.cpl")]
        public static extern nint BluetoothFindFirstRadio(ref BluetoothFindRadioParams parameters, out nint radio);

        [DllImport("bthprops.cpl")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool BluetoothFindNextRadio(nint findHandle, out nint radio);

        [DllImport("bthprops.cpl")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool BluetoothFindRadioClose(nint findHandle);

        [DllImport("bthprops.cpl")]
        public static extern uint BluetoothGetDeviceInfo(nint radio, ref BluetoothDeviceInfo info);

        [DllImport("bthprops.cpl")]
        public static extern uint BluetoothEnumerateInstalledServices(nint radio, ref BluetoothDeviceInfo info, ref uint count, [Out] Guid[]? guids);

        [DllImport("bthprops.cpl")]
        public static extern uint BluetoothSetServiceState(nint radio, ref BluetoothDeviceInfo info, ref Guid guidService, uint flags);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(nint handle);
    }
}
