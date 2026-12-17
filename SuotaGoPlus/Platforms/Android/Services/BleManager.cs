using Plugin.BLE;
using Plugin.BLE.Abstractions;
using Plugin.BLE.Abstractions.Contracts;
using Plugin.BLE.Abstractions.Extensions;
using Prism.Events;
using Prism.Logging;
using suota_pgp.Model;
using suota_pgp.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace suota_pgp.Droid.Services
{
    /// <summary>
    /// Dummy GATT callback for connection priority request.
    /// </summary>
    internal class DummyGattCallback : Android.Bluetooth.BluetoothGattCallback
    {
    }

    /// <summary>
    /// Bluetooth Low Energy Manager.
    /// Used to communicate with a Go+.
    /// </summary>
    internal class BleManager : IBleManager
    {
        private IAdapter _adapter;
        private IBluetoothLE _ble;
        private IEventAggregator _aggregator;
        private ILoggerFacade _logger;
        private INotifyManager _notifyManager;
        private IStateManager _stateManager;
        private Dictionary<Guid, ICharacteristic> _charCache;
        private Dictionary<GoPlus, IDevice> _devicesFound;
        private List<ICharacteristic> _registeredNotifyChar;

        /// <summary>
        /// Initialize a new instance of 'BleManager'.
        /// </summary>
        /// <param name="aggregator">Prism dependency injected IEventAggregator.</param>
        public BleManager(IBluetoothLE ble,
                          IEventAggregator aggregator,
                          INotifyManager notifyManager,
                          ILoggerFacade logger,
                          IStateManager stateManager)
        {
            _aggregator = aggregator;
            _charCache = new Dictionary<Guid, ICharacteristic>();
            _devicesFound = new Dictionary<GoPlus, IDevice>();
            _registeredNotifyChar = new List<ICharacteristic>();
            _ble = ble;
            _ble.StateChanged += _ble_StateChanged;
            _adapter = _ble.Adapter;
            _adapter.ScanMode = ScanMode.Balanced;
            _adapter.DeviceConnected += _adapter_DeviceConnected;
            _adapter.DeviceConnectionLost += _adapter_DeviceConnectionLost;
            _adapter.DeviceDisconnected += _adapter_DeviceDisconnected;
            _adapter.DeviceDiscovered += _adapter_DeviceDiscovered;
            _adapter.ScanTimeoutElapsed += _adapter_ScanTimeoutElapsed;
            _logger = logger;
            _notifyManager = notifyManager;
            _stateManager = stateManager;

            PublishBluetoothState(_ble.State);
        }

        /// <summary>
        /// Get Paired or Connected devices.
        /// </summary>
        /// <returns></returns>
        public List<GoPlus> GetBondedDevices()
        {
            List<IDevice> devices = NativeBondedIDevices();
            List<GoPlus> pgpList = new List<GoPlus>();
            foreach (var d in devices)
                _logger.Log($"system device: name={d.Name ?? "<null>"} addr={d.Id}", Category.Info, Priority.None);
            var nativeBonded = Android.Bluetooth.BluetoothAdapter.DefaultAdapter?.BondedDevices;
            _logger.Log($"native bonded count={nativeBonded?.Count ?? -1}", Category.Info, Priority.None);
            if (nativeBonded != null)
                foreach (var nd in nativeBonded)
                    _logger.Log($"native bonded: name={nd.Name ?? "<null>"} addr={nd.Address} state={nd.BondState}", Category.Info, Priority.None);

            foreach (var device in devices)
            {
                if (device.Name != null && device.Name.StartsWith(Constants.GoPlusName, StringComparison.Ordinal))
                {
                    var androidDev = (Android.Bluetooth.BluetoothDevice)device.NativeDevice;
                    GoPlus pgp = new GoPlus()
                    {
                        Name = androidDev.Name,
                        BtAddress = androidDev.Address
                    };

                    _devicesFound[pgp] = device;
                    pgpList.Add(pgp);
                }
            }

            if (pgpList.Count == 0)
            {
                _notifyManager.ShowShortToast("No paired Pokemon GO Plus found. Please make sure it's connected via Pokemon GO.");
            }

            return pgpList;
        }

        /// <summary>
        /// Scan for patched Go+ devices.
        /// </summary>
        public async void Scan()
        {
            _devicesFound.Clear();

            try
            {
                if (_stateManager.State != AppState.Idle && 
                    _stateManager.State != AppState.Suota)
                    return;

                _logger.Log("Scanning for Go+ Devices.", Category.Info, Priority.None);
                _stateManager.State = AppState.Scanning;
                await _adapter.StartScanningForDevicesAsync();
            }
            catch (Exception e)
            {
                _logger.Log($"Unable to scan for GO+ Devices. Reason: {e.Message}", Category.Info, Priority.None);
                _stateManager.State = AppState.Idle;
            }
        }

        /// <summary>
        /// Prematurely end scan.
        /// </summary>
        public async void StopScan()
        {
            if (_stateManager.State != AppState.Scanning)
                return;

            _logger.Log("Stopping scan for GO+ Devices", Category.Info, Priority.None);
            await _adapter.StopScanningForDevicesAsync();

            _stateManager.State = AppState.Idle;
        }

        /// <summary>
        /// Remove an existing bond.
        /// </summary>
        /// <param name="device">Go+ to unbond.</param>
        public void RemoveBond(GoPlus device)
        {
            if (device == null)
            {
                throw new ArgumentNullException("device");
            }

            IDevice native = EnsureDevice(device);
            var androidDev = (Android.Bluetooth.BluetoothDevice) native.NativeDevice;
            var mi = androidDev.Class.GetMethod("removeBond", null);
            mi.Invoke(androidDev, null);
        }

        private List<IDevice> NativeBondedIDevices()
        {
            var result = new List<IDevice>();
            var nativeBonded = Android.Bluetooth.BluetoothAdapter.DefaultAdapter?.BondedDevices;
            if (nativeBonded == null) return result;
            foreach (var nd in nativeBonded)
            {
                try
                {
                    var known = _adapter.GetKnownDevicesByIds(new[] { MacToDeviceId(nd.Address) });
                    if (known != null)
                        foreach (var k in known) { result.Add(k); break; }
                }
                catch { }
            }
            return result;
        }

        private async Task<ICharacteristic> ResolveCharacteristic(IDevice pgp, Guid charUuid)
        {
            if (_charCache.TryGetValue(charUuid, out var cached)) return cached;
            Guid serviceUuid = Constants.Char2ServiceMap[charUuid];
            for (int attempt = 0; attempt < Constants.RetryCount; attempt++)
            {
                try
                {
                    IService service = await pgp.GetServiceAsync(serviceUuid);
                    if (service == null)
                    {
                        _logger.Log($"Service {serviceUuid} not found, discovering (attempt {attempt + 1})", Category.Warn, Priority.None);
                        var services = await pgp.GetServicesAsync();
                        _logger.Log($"Discovered {services?.Count() ?? 0} services: {string.Join(", ", (services ?? Enumerable.Empty<IService>()).Select(x => x.Id.ToString()))}", Category.Info, Priority.None);
                        foreach (var sv in services)
                            if (sv.Id == serviceUuid) { service = sv; break; }
                    }
                    if (service != null)
                    {
                        var ch = await service.GetCharacteristicAsync(charUuid);
                        if (ch != null) { _charCache[charUuid] = ch; return ch; }
                    }
                }
                catch (Exception ex)
                {
                    _logger.Log($"Resolve {charUuid} failed (attempt {attempt + 1}): {ex.Message}", Category.Exception, Priority.High);
                }
                await Task.Delay(Constants.DelayMS);
            }
            return null;
        }

        private static Guid MacToDeviceId(string mac)
        {
            // Plugin.BLE derives IDevice.Id as 00000000-0000-0000-0000-<mac bytes>
            string hex = (mac ?? "").Replace(":", "").ToLowerInvariant();
            return new Guid("00000000-0000-0000-0000-" + hex.PadRight(12, '0'));
        }

        /// <summary>
        /// Make sure the GoPlus is present in _devicesFound, re-resolving the system
        /// paired device by Bluetooth address if needed (the cache is cleared on every
        /// scan/refresh, so a stale GoPlus instance must still resolve).
        /// </summary>
        private IDevice EnsureDevice(GoPlus device)
        {
            if (device == null) throw new ArgumentNullException("device");
            if (_devicesFound.TryGetValue(device, out IDevice found)) return found;

            foreach (IDevice sysDev in NativeBondedIDevices())
            {
                var androidDev = (Android.Bluetooth.BluetoothDevice)sysDev.NativeDevice;
                if (string.Equals(androidDev.Address, device.BtAddress, StringComparison.OrdinalIgnoreCase))
                {
                    _devicesFound[device] = sysDev;
                    _logger.Log($"Re-resolved paired device {androidDev.Address} ({androidDev.Name})", Category.Info, Priority.None);
                    return sysDev;
                }
            }
            // last resort: native bonded list -> connect by known device id
            var nativeBonded = Android.Bluetooth.BluetoothAdapter.DefaultAdapter?.BondedDevices;
            if (nativeBonded != null)
            {
                foreach (var nd in nativeBonded)
                {
                    if (string.Equals(nd.Address, device.BtAddress, StringComparison.OrdinalIgnoreCase))
                    {
                        var id = MacToDeviceId(nd.Address);
                        var known = _adapter.GetKnownDevicesByIds(new[] { id });
                        if (known != null)
                            foreach (var k in known)
                            {
                                _devicesFound[device] = k;
                                _logger.Log($"Re-resolved known device {nd.Address} ({nd.Name})", Category.Info, Priority.None);
                                return k;
                            }
                    }
                }
            }
            throw new ArgumentException("This device does not exist in discovered devices");
        }

        /// <summary>
        /// Connect to a Go+ device.
        /// </summary>
        /// <param name="device">Go+ to connect.</param>
        public async Task ConnectDevice(GoPlus device)
        {
            if (device == null)
            {
                throw new ArgumentNullException("device");
            }

            IDevice native = EnsureDevice(device);

            // Make sure the device is bonded (SUOTA unpairs the Go+ at the end, and the
            // patched extractor device is often not paired yet) — otherwise connecting
            // just triggers a pairing attempt and hangs.
            try
            {
                var androidDev = (Android.Bluetooth.BluetoothDevice)native.NativeDevice;
                if (androidDev.BondState.ToString() != "Bonded")
                {
                    _logger.Log($"Device not bonded (state={androidDev.BondState}), creating bond...", Category.Info, Priority.None);
                    androidDev.CreateBond();
                    bool bonded = false;
                    for (int i = 0; i < 30 && !bonded; i++)
                    {
                        await Task.Delay(500);
                        var bs = androidDev.BondState.ToString();
                        _logger.Log($"Bond state -> {bs}", Category.Info, Priority.None);
                        if (bs == "Bonded") bonded = true;
                        else if (bs == "None") break;
                    }
                    if (!bonded)
                        _logger.Log("Bonding did not complete in 15s, trying to connect anyway", Category.Warn, Priority.None);
                }
            }
            catch (Exception bex) { _logger.Log($"Bond check failed: {bex.Message}", Category.Warn, Priority.None); }

            // There should only be one connection at a time.
            foreach (IDevice connectedDevice in _adapter.ConnectedDevices)
            {
                _logger.Log("Connected device already exists! Disconnecting.", Category.Info, Priority.None);
                await _adapter.DisconnectDeviceAsync(connectedDevice);
            }

            _charCache.Clear();

            _logger.Log("Connecting to Pokemon GO Plus.", Category.Info, Priority.None);
            
            // Wait a bit before connecting.
            await Task.Delay(Constants.DelayMS);

            for (int i = 0; i < Constants.RetryCount; i++)
            {
                try
                {
                    // Connect via known-device id so Plugin.BLE creates a FRESH IDevice:
                    // after the Go+ reboots into SUOTA mode its GATT table changes (adds fef5),
                    // and reusing a cached IDevice would keep the old (stale) service list.
                    var cts = new System.Threading.CancellationTokenSource(30000);
                    IDevice fresh = await _adapter.ConnectToKnownDeviceAsync(MacToDeviceId(device.BtAddress), new Plugin.BLE.Abstractions.ConnectParameters(), cts.Token);
                    _devicesFound[device] = fresh;
                    native = fresh;
                    _logger.Log("Successfully connected to Pokemon GO Plus.", Category.Info, Priority.None);

                    // Small delay after connection before starting operations
                    await Task.Delay(500);
                    return;
                }
                catch (Exception e)
                {
                    if (i < Constants.RetryCount - 1)
                    {
                        _logger.Log($"Error connecting to Pokemon GO Plus: {e.Message}. Trying Again.", Category.Exception, Priority.High);
                        await Task.Delay(Constants.DelayMS);
                    }
                    else
                    {
                        _logger.Log($"Error connecting to Pokemon GO Plus: {e.Message}.", Category.Exception, Priority.High);
                        _notifyManager.ShowShortToast("Unable to connect to Pokemon GO Plus.");
                    }
                }
            }

            _logger.Log($"Unable to Connect to Pokemon GO Plus.", Category.Exception, Priority.High);
            throw new Exception("Unable to Connect to Pokemon GO Plus");
        }

        /// <summary>
        /// Disconnect from a Go+ device.
        /// </summary>
        /// <param name="device">Go+ to disconnect from.</param>
        public async Task DisconnectDevice(GoPlus device)
        {
            if (device == null)
            {
                throw new ArgumentNullException("device");
            }

            IDevice native = EnsureDevice(device);

            await Task.Delay(Constants.DelayMS);

            // Disconnect the device if connected.
            if (_adapter.ConnectedDevices.Contains(native))
            {
                _logger.Log("Disconnecting from Go+ device.", Category.Info, Priority.None);
                await _adapter.DisconnectDeviceAsync(native);
            }
        }

        /// <summary>
        /// Write to a BLE Characteristic.
        /// </summary>
        /// <param name="device"></param>
        /// <param name="charUuid"></param>
        /// <param name="value"></param>
        /// <returns></returns>
        public async Task WriteCharacteristic(GoPlus device, Guid charUuid, byte value, bool noResponse = false)
        {
            await WriteCharacteristic(device, charUuid, new byte[] { value }, noResponse);
        }

        /// <summary>
        /// Write to a BLE Characteristic.
        /// </summary>
        /// <param name="device"></param>
        /// <param name="charUuid"></param>
        /// <param name="value"></param>
        /// <returns></returns>
        public async Task WriteCharacteristic(GoPlus device, Guid charUuid, short value, bool noResponse = false)
        {
            byte[] b = new byte[2];
            b[0] = (byte)value;
            b[1] = (byte)(((uint)value >> 8) & 0xFF);
            await WriteCharacteristic(device, charUuid, b, noResponse);
        }

        /// <summary>
        /// Write to a BLE Characteristic.
        /// </summary>
        /// <param name="device"></param>
        /// <param name="charUuid"></param>
        /// <param name="value"></param>
        public async Task WriteCharacteristic(GoPlus device, Guid charUuid, int value, bool noResponse = false)
        {
            byte[] b = new byte[4];
            b[0] = (byte)value;
            b[1] = (byte)(((uint)value >>  8) & 0xFF);
            b[2] = (byte)(((uint)value >> 16) & 0xFF);
            b[3] = (byte)(((uint)value >> 24) & 0xFF);

            await WriteCharacteristic(device, charUuid, b, noResponse);
        }

        /// <summary>
        /// Write to a BLE Characteristic.
        /// </summary>
        /// <param name="device"></param>
        /// <param name="charUuid"></param>
        /// <param name="value"></param>
        /// <param name="noResponse">Use write without response</param>
        /// <param name="skipPreDelay">Skip the pre-write delay (for rapid data transfers)</param>
        public async Task WriteCharacteristic(GoPlus device, Guid charUuid, byte[] value, bool noResponse = false, bool skipPreDelay = false)
        {
            if (device == null)
                throw new ArgumentNullException("device");

            if (charUuid == null)
                throw new ArgumentNullException("charUuid");

            if (value == null || value.Length == 0)
                throw new ArgumentNullException("value");

            if (value.Length > Constants.ChunkSize)
            {
                throw new ArgumentException($"Length must be less than {Constants.ChunkSize}", "value");
            }

            IDevice pgp = EnsureDevice(device);

            if (!_adapter.ConnectedDevices.Contains(pgp))
            {
                throw new Exception("This device is not connected");
            }

            // Wait a bit before writing (skip for rapid data transfers)
            if (!skipPreDelay)
            {
                await Task.Delay(Constants.DelayMS);
            }

            ICharacteristic characteristic = await ResolveCharacteristic(pgp, charUuid);

            if (characteristic == null)
                throw new Exception($"Characteristic {charUuid} not found on device");

            if (!characteristic.CanWrite)
            {
                throw new Exception("Characteristic is not writable");
            }

            characteristic.WriteType = (noResponse) ? CharacteristicWriteType.WithoutResponse :
                                                      CharacteristicWriteType.Default;

            for (int i = 0; i < Constants.RetryCount; i++)
            {
                try
                {
                    int writeResult = await characteristic.WriteAsync(value);
                    if (writeResult == 0) // GattStatus.Success
                        return;
                    else
                    {
                        _charCache.Remove(charUuid); // evict stale characteristic
                        if (i < Constants.RetryCount - 1)
                        {
                            _aggregator.GetEvent<PrismEvents.ProgressUpdateEvent>().Publish(new Progress($"Write to characteristic unsuccessful, trying again."));
                            _logger.Log($"Write to characteristic unsuccessful, trying again.", Category.Exception, Priority.High);
                            // re-resolve characteristic for next attempt
                            try
                            {
                                Guid svcUuid2 = Constants.Char2ServiceMap[charUuid];
                                var svc2 = await pgp.GetServiceAsync(svcUuid2);
                                if (svc2 != null)
                                {
                                    characteristic = await svc2.GetCharacteristicAsync(charUuid);
                                    if (characteristic != null) _charCache[charUuid] = characteristic;
                                }
                            }
                            catch { }
                            if (characteristic == null)
                                throw new Exception("characteristic lost");
                        }
                    }
                }
                catch (Exception e)
                {
                    _logger.Log($"Error writing characteristic: {e.Message}. Trying again.", Category.Exception, Priority.High);
                    _aggregator.GetEvent<PrismEvents.ProgressUpdateEvent>().Publish(new Progress($"Error writing characteristic: {e.Message}. Trying again."));
                }
                await Task.Delay(1000);
            }

            throw new Exception("Unable to write to characteristic");
        }

        /// <summary>
        /// Read a BLE Characteristic.
        /// </summary>
        /// <param name="device"></param>
        /// <param name="charUuid"></param>
        /// <param name="value"></param>
        public async Task<byte[]> ReadCharacteristic(GoPlus device, Guid charUuid)
        {
            if (device == null)
                throw new ArgumentNullException("device");

            if (charUuid == null)
                throw new ArgumentNullException("charUuid");

            
            IDevice pgp = EnsureDevice(device);

            if (!_adapter.ConnectedDevices.Contains(pgp))
                throw new Exception("This device is not connected");

            // Wait a bit before reading.
            await Task.Delay(Constants.DelayMS);

            ICharacteristic characteristic = await ResolveCharacteristic(pgp, charUuid);
            if (characteristic == null)
                throw new Exception($"Characteristic {charUuid} not found on device");

            if (characteristic.CanRead)
            {
                for (int i = 0; i < Constants.RetryCount; i++)
                {
                    try
                    {
                        var (data, readResult) = await characteristic.ReadAsync();
                        if (readResult == 0) return data;
                        return data;
                    }
                    catch (Exception e)
                    {
                        if (i < Constants.RetryCount - 1)
                        {
                            _logger.Log($"Error reading characteristic: {e.Message}. Trying again.", Category.Exception, Priority.High);
                            _aggregator.GetEvent<PrismEvents.ProgressUpdateEvent>().Publish(new Progress($"Error reading characteristic: {e.Message}. Trying again."));
                            await Task.Delay(1000);
                        }
                    }
                }
            }
            else
            {
                throw new Exception("Characteristic is not readable");
            }

            throw new Exception("Unable to read characteristic");
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="device"></param>
        /// <param name="charUuid"></param>
        /// <returns></returns>
        public async Task NotifyRegister(GoPlus device, Guid charUuid)
        {
            if (device == null)
                throw new ArgumentNullException("device");

            if (charUuid == null)
                throw new ArgumentNullException("charUuid");


            IDevice pgp = EnsureDevice(device);

            if (!_adapter.ConnectedDevices.Contains(pgp))
                throw new Exception("This device is not connected");

            ICharacteristic characteristic;

            // Wait a delay first
            await Task.Delay(1000);

            characteristic = await ResolveCharacteristic(pgp, charUuid);
            if (characteristic == null)
                throw new Exception($"Characteristic {charUuid} not found on device");

            _registeredNotifyChar.Add(characteristic);

            characteristic.ValueUpdated += KeyChar_ValueUpdated;

            await characteristic.StartUpdatesAsync();
        }
        
        /// <summary>
        /// 
        /// </summary>
        /// <param name="device"></param>
        /// <param name="charUuid"></param>
        /// <returns></returns>
        public async Task NotifyUnregister(GoPlus device, Guid charUuid)
        {
            if (device == null)
                throw new ArgumentNullException("device");

            if (charUuid == null)
                throw new ArgumentNullException("charUuid");

            IDevice pgp = EnsureDevice(device);

            if (!_adapter.ConnectedDevices.Contains(pgp))
                throw new Exception("This device is not connected");

            ICharacteristic characteristic;

            // Wait a delay first
            await Task.Delay(Constants.DelayMS);

            if (_charCache.ContainsKey(charUuid))
            {
                characteristic = _charCache[charUuid];
            }
            else
            {
                Guid serviceUuid = Constants.Char2ServiceMap[charUuid];

                IService service = await pgp.GetServiceAsync(serviceUuid);

                characteristic = await service.GetCharacteristicAsync(charUuid);

                _charCache[charUuid] = characteristic;
            }

            characteristic.ValueUpdated -= KeyChar_ValueUpdated;

            await characteristic.StopUpdatesAsync();
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="state"></param>
        private void PublishBluetoothState(BluetoothState state)
        {
            _aggregator.GetEvent<ManagerEvents.BluetoothStateChangedEvent>().Publish(state);
        }

        #region Events

        private void KeyChar_ValueUpdated(object sender, Plugin.BLE.Abstractions.EventArgs.CharacteristicUpdatedEventArgs e)
        {
            Guid uuid = e.Characteristic.Id;
            byte[] value = e.Characteristic.Value;
            string valStr = Helper.ByteArrayToString(value);
            _logger.Log($"Characteristic updated {uuid}; New value {valStr}", Category.Info, Priority.None);
            var charValue = new CharacteristicUpdate(uuid, value);
            _aggregator.GetEvent<PrismEvents.CharacteristicUpdatedEvent>().Publish(charValue);
        }

        private void _adapter_DeviceDiscovered(object sender, Plugin.BLE.Abstractions.EventArgs.DeviceEventArgs e)
        {
            IDevice device = e.Device;
            var androidDev = (Android.Bluetooth.BluetoothDevice)device.NativeDevice;

            string name = string.IsNullOrWhiteSpace(androidDev.Name) ? "<No Name>" : androidDev.Name;

            _logger.Log($"Device discovered. Name: {name} Address: {androidDev.Address}", Category.Debug, Priority.None);

            foreach (var record in device.AdvertisementRecords)
            {
                if (record.Type == AdvertisementRecordType.UuidsComplete128Bit)
                {
                    Guid guid = Helper.ByteArrayToGuid(record.Data);

                    if (Constants.ExtractorServiceUuid.Equals(guid) ||
                        Constants.GoPlusServiceUuuid.Equals(guid) ||
                        Constants.SpotaServiceUuid.Equals(guid))
                    {
                        _logger.Log($"GO Plus Discovered!", Category.Info, Priority.None);
                        GoPlus pgp = new GoPlus()
                        {
                            Name = androidDev.Name,
                            BtAddress = androidDev.Address
                        };
                        _devicesFound[pgp] = device;
                        _aggregator.GetEvent<PrismEvents.GoPlusFoundEvent>().Publish(pgp);
                    }
                }
                else if (record.Type == AdvertisementRecordType.UuidsComplete16Bit)
                {
                    if (androidDev.Name != null && androidDev.Name.StartsWith(Constants.GoPlusName, StringComparison.Ordinal))
                    {
                        if (record.Data != null &&
                            record.Data.Length > 1 && 
                            record.Data[0] == Constants.SuotaAdvertisementUuid[0] &&
                            record.Data[1] == Constants.SuotaAdvertisementUuid[1])
                        {
                            _logger.Log($"GO Plus SUOTA Discovered!", Category.Info, Priority.None);
                            GoPlus pgp = new GoPlus()
                            {
                                Name = androidDev.Name,
                                BtAddress = androidDev.Address
                            };
                            _devicesFound[pgp] = device;
                            _aggregator.GetEvent<PrismEvents.GoPlusFoundEvent>().Publish(pgp);
                        }
                    }
                }
            } 
        }

        private void _adapter_ScanTimeoutElapsed(object sender, EventArgs e)
        {
            _logger.Log($"Scanning timeout elapsed.", Category.Info, Priority.None);
            _stateManager.State = AppState.Idle;
        }

        private void _adapter_DeviceConnected(object sender, Plugin.BLE.Abstractions.EventArgs.DeviceEventArgs e)
        {
            _logger.Log($"Connected to {e.Device.Name}", Category.Info, Priority.None);
        }

        private void _adapter_DeviceDisconnected(object sender, Plugin.BLE.Abstractions.EventArgs.DeviceEventArgs e)
        {
            _logger.Log($"Disconnected from {e.Device.Name}", Category.Info, Priority.None);
        }

        private void _adapter_DeviceConnectionLost(object sender, Plugin.BLE.Abstractions.EventArgs.DeviceErrorEventArgs e)
        {
            _logger.Log($"Connection lost from {e.Device.Name}", Category.Info, Priority.None);
        }

        private void _ble_StateChanged(object sender, Plugin.BLE.Abstractions.EventArgs.BluetoothStateChangedArgs e)
        {
            PublishBluetoothState(e.NewState);
        }

        #endregion
    }
}