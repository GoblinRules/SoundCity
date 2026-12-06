using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;

namespace SoundCity.Core;

public sealed record AirPodsScanState(bool Running, string? Error, IReadOnlyList<AirPodsSignal> Signals);

public interface IAirPodsScanner : IDisposable
{
    void Start();
    void Stop();
    AirPodsScanState Read();
}

/// <summary>Passive, bounded BLE listening. Does not connect, pair, or write to headphones.</summary>
public sealed class AirPodsScanner : IAirPodsScanner
{
    private readonly object gate = new();
    private readonly AirPodsSignalTracker tracker;
    private BluetoothLEAdvertisementWatcher? watcher;
    private string? error;
    private bool disposed;

    public AirPodsScanner(DeviceProfile profile)
    {
        if (!AirPodsProtocol.Supports(profile)) throw new ArgumentException("This model has no verified AirPods battery decoder.", nameof(profile));
        tracker = new(profile);
    }

    public void Start()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            StopLocked();
            error = null;
            try
            {
                watcher = new() { ScanningMode = BluetoothLEScanningMode.Passive };
                watcher.Received += Received;
                watcher.Stopped += Stopped;
                watcher.Start();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                StopLocked();
                error = "Windows could not start Bluetooth LE listening. Check that Bluetooth is on and your adapter supports LE scanning.";
            }
        }
    }

    public AirPodsScanState Read()
    {
        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            return new(watcher is not null, error, tracker.Recent(now));
        }
    }

    public void Stop() { lock (gate) StopLocked(); }

    private void StopLocked()
    {
        var old = watcher;
        watcher = null;
        tracker.Clear();
        if (old is null) return;
        old.Received -= Received;
        old.Stopped -= Stopped;
        try { old.Stop(); } catch (Exception ex) when (ex is not OutOfMemoryException) { /* Adapter may have disappeared. */ }
    }

    private void Stopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
    {
        lock (gate)
        {
            if (!ReferenceEquals(sender, watcher)) return;
            if (args.Error != BluetoothError.Success)
                error = $"Bluetooth LE listening stopped ({args.Error}). Turn Bluetooth on, then try again.";
            StopLocked();
        }
    }

    private void Received(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        lock (gate)
        {
            if (!ReferenceEquals(sender, watcher)) return;
            try
            {
                foreach (var manufacturer in args.Advertisement.ManufacturerData)
                {
                    if (manufacturer.CompanyId != AirPodsProtocol.AppleCompanyId || manufacturer.Data.Length > 255) continue;
                    using var reader = DataReader.FromBuffer(manufacturer.Data);
                    var bytes = new byte[manufacturer.Data.Length];
                    reader.ReadBytes(bytes);
                    if (AirPodsProtocol.TryParse(manufacturer.CompanyId, bytes) is { } reading)
                        tracker.Observe(args.BluetoothAddress, reading, args.RawSignalStrengthInDBm, DateTimeOffset.UtcNow);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                StopLocked();
                error = "Windows stopped supplying Bluetooth LE data. Check your Bluetooth adapter, then try again.";
            }
        }
    }

    public void Dispose()
    {
        lock (gate) { StopLocked(); disposed = true; }
    }
}
