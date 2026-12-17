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
        // Concurrent: adapter events arrive on background threads while the UI/flow
        // threads read these caches - a plain Dictionary can miss entries or corrupt
        // under concurrent read/write.
        private System.Collections.Concurrent.ConcurrentDictionary<Guid, ICharacteristic> _charCache;
        private System.Collections.Concurrent.ConcurrentDictionary<GoPlus, IDevice> _devicesFound;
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
            _charCache = new System.Collections.Concurrent.ConcurrentDictionary<Guid, ICharacteristic>();
            _devicesFound = new System.Collections.Concurrent.ConcurrentDictionary<GoPlus, IDevice>();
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

        private Android.Bluetooth.BluetoothDevice GetNativeBluetoothDevice(GoPlus device)
        {
            if (device == null) return null;
            if (_devicesFound.TryGetValue(device, out IDevice found) &&
                found?.NativeDevice is Android.Bluetooth.BluetoothDevice cached)
                return cached;
            var adapter = Android.Bluetooth.BluetoothAdapter.DefaultAdapter;
            if (adapter == null || string.IsNullOrEmpty(device.BtAddress)) return null;
            return adapter.GetRemoteDevice(device.BtAddress);
        }

        /// <summary>
        /// True when the system holds a bond (BOND_BONDED=12) for this device.
        /// </summary>
        public bool IsBonded(GoPlus device)
        {
            try
            {
                var nd = GetNativeBluetoothDevice(device);
                return nd != null && Convert.ToInt32(nd.BondState) == BondReceiver.BondBonded;
            }
            catch { return false; }
        }

        /// <summary>
        /// In-app pairing with a (patched) Go+: issues createBond() and waits for
        /// BOND_BONDED. On Android 17 beta the BT stack can abort/restart mid-pairing
        /// (HCI timeout), so whenever the adapter comes back ON we re-issue createBond.
        /// A system pairing dialog, if any, is auto-confirmed (Just Works).
        /// </summary>
        public async Task<bool> EnsureBondedAsync(GoPlus device, int timeoutMs = 90000)
        {
            var native = GetNativeBluetoothDevice(device);
            if (native == null)
            {
                _logger.Log("EnsureBonded: no native BluetoothDevice for " + (device?.BtAddress ?? "<null>"), Category.Warn, Priority.None);
                return false;
            }
            if (IsBonded(device))
            {
                _logger.Log("EnsureBonded: already bonded to " + native.Address, Category.Info, Priority.None);
                return true;
            }

            var ctx = Android.App.Application.Context;
            var receiver = new BondReceiver
            {
                TargetMac = native.Address,
                Log = m => _logger.Log(m, Category.Info, Priority.None)
            };
            var filter = new Android.Content.IntentFilter();
            filter.AddAction(Android.Bluetooth.BluetoothDevice.ActionBondStateChanged);
            filter.AddAction(Android.Bluetooth.BluetoothAdapter.ActionStateChanged);
            filter.AddAction(Android.Bluetooth.BluetoothDevice.ActionPairingRequest);
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                ctx.RegisterReceiver(receiver, filter, Android.Content.ReceiverFlags.NotExported);
            else
                ctx.RegisterReceiver(receiver, filter);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool createBondIssued = false;
            var adapter0 = Android.Bluetooth.BluetoothAdapter.DefaultAdapter;
            int lastAdapterState = adapter0 == null ? 10 : Convert.ToInt32(adapter0.State); // STATE_OFF=10
            const int stateOn = 12; // STATE_ON=12
            _logger.Log($"EnsureBonded: pairing with {native.Address} (timeout {timeoutMs / 1000}s)...", Category.Info, Priority.None);
            try
            {
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    if (receiver.Bonded || IsBonded(device))
                    {
                        _logger.Log("EnsureBonded: BONDED to " + native.Address, Category.Info, Priority.None);
                        return true;
                    }
                    if (receiver.BondFailed)
                    {
                        _logger.Log("EnsureBonded: bond failed (BOND_NONE), will retry", Category.Warn, Priority.None);
                        receiver.BondFailed = false;
                        createBondIssued = false;
                    }
                    var adapter = Android.Bluetooth.BluetoothAdapter.DefaultAdapter;
                    int state = adapter == null ? 10 : Convert.ToInt32(adapter.State);
                    if (state != lastAdapterState)
                    {
                        _logger.Log($"EnsureBonded: adapter state {lastAdapterState} -> {state} (stack restarted?)", Category.Info, Priority.None);
                        lastAdapterState = state;
                        if (state == stateOn)
                            createBondIssued = false; // fresh stack: re-issue createBond
                    }
                    if (state == stateOn && !createBondIssued && !IsBonded(device))
                    {
                        // IMPORTANT: createBond(TRANSPORT_LE). With transport AUTO the stack
                        // first tries a BR/EDR (classic) page for this LE-only device ->
                        // PAGE_TIMEOUT (0x04) -> silent bond failure on Android 17.
                        const int transportLe = 2; // BluetoothDevice.TRANSPORT_LE
                        _logger.Log("EnsureBonded: calling createBond(TRANSPORT_LE)...", Category.Info, Priority.None);
                        try
                        {
                            var mi = native.Class.GetMethod("createBond", new Java.Lang.Class[] { Java.Lang.Integer.Type });
                            var res = mi?.Invoke(native, new Java.Lang.Object[] { Java.Lang.Integer.ValueOf(transportLe) });
                            _logger.Log("EnsureBonded: createBond(LE) returned " + res, Category.Info, Priority.None);
                        }
                        catch (Exception ex)
                        {
                            _logger.Log("EnsureBonded: createBond(LE) reflection failed (" + ex.Message + "), trying public CreateBond()", Category.Warn, Priority.None);
                            try
                            {
                                bool ok = native.CreateBond();
                                _logger.Log("EnsureBonded: CreateBond() returned " + ok, Category.Info, Priority.None);
                            }
                            catch (Exception ex2)
                            {
                                _logger.Log("EnsureBonded: CreateBond() failed: " + ex2.Message, Category.Exception, Priority.High);
                            }
                        }
                        createBondIssued = true;
                    }
                    await Task.Delay(500);
                }
                _logger.Log("EnsureBonded: TIMEOUT waiting for bond", Category.Warn, Priority.None);
                return IsBonded(device);
            }
            finally
            {
                try { ctx.UnregisterReceiver(receiver); } catch { }
            }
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
            // Service discovery after a fresh connection can take seconds on some
            // stacks (Pixel/Broadcom, newer Android). The old loop retried 3 times
            // with only 7ms between attempts, so every attempt hit the same
            // not-yet-discovered state. Retry with real delays instead.
            const int maxAttempts = 10;
            bool reconnectDone = false;
            bool nativeDiagDone = false;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    IService service = await pgp.GetServiceAsync(serviceUuid);
                    if (service == null)
                    {
                        var services = await pgp.GetServicesAsync();
                        int count = services?.Count() ?? 0;
                        _logger.Log($"Service {serviceUuid} not found yet, {count} services discovered (attempt {attempt + 1}/{maxAttempts})", Category.Warn, Priority.None);
                        if (count == 0 && !reconnectDone)
                        {
                            // The connect-time discovery came back empty and that empty
                            // result is stickied for this connection (even native
                            // discoverServices() re-returns it instantly). Only a fresh
                            // connection gets a fresh discovery state machine.
                            reconnectDone = true;
                            await ReconnectForFreshDiscovery(pgp);
                            continue;
                        }
                        if (count == 0 && !nativeDiagDone)
                        {
                            // Still empty after a fresh connection: run the native
                            // discovery once for ground-truth diagnostics in the logs.
                            nativeDiagDone = true;
                            await ForceNativeDiscovery(pgp);
                            continue;
                        }
                        foreach (var sv in services ?? Enumerable.Empty<IService>())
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
                if (attempt < maxAttempts - 1)
                    await Task.Delay(1500);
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
        public async Task ConnectDevice(GoPlus device, bool ensureBond = false)
        {
            if (device == null)
            {
                throw new ArgumentNullException("device");
            }

            // Stop scanning first: simultaneous LE scan + pairing can wedge the
            // controller on some devices (HCI timeout -> BT stack restart).
            if (_stateManager.State == AppState.Scanning)
            {
                _logger.Log("Stopping scan before connecting.", Category.Info, Priority.None);
                StopScan();
                await Task.Delay(1000);
            }

            IDevice native = EnsureDevice(device);

            // Pair in-app when requested and not bonded yet (SUOTA unpairs the Go+;
            // the patched extractor firmware may need an encrypted link).
            if (ensureBond && !IsBonded(device))
            {
                _logger.Log("Device is not bonded - starting in-app pairing...", Category.Info, Priority.None);
                bool bonded = await EnsureBondedAsync(device);
                if (!bonded)
                    throw new Exception("Pairing failed - could not bond with the device. Check the logs and try again.");
                _logger.Log("Bond established, connecting...", Category.Info, Priority.None);
            }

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
                    // Prefer connecting the scanned/cached IDevice directly (fresh after a scan,
                    // so GATT discovery is current). Fall back to known-device connect (fresh IDevice
                    // by id) if the device needs bonding (e.g. after SUOTA reboot).
                    var cts = new System.Threading.CancellationTokenSource(20000);
                    try
                    {
                        await _adapter.ConnectToDeviceAsync(native, new Plugin.BLE.Abstractions.ConnectParameters(), cts.Token);
                    }
                    catch
                    {
                        _logger.Log("Direct connect failed, trying known-device connect (may need pairing)...", Category.Warn, Priority.None);
                        try
                        {
                            var cts2 = new System.Threading.CancellationTokenSource(30000);
                            IDevice fresh = await _adapter.ConnectToKnownDeviceAsync(MacToDeviceId(device.BtAddress), new Plugin.BLE.Abstractions.ConnectParameters(), cts2.Token);
                            _devicesFound[device] = fresh;
                            native = fresh;
                        }
                        catch
                        {
                            // Last resort: background/auto connection - uses a different
                            // initiating procedure which some stacks handle better.
                            _logger.Log("Known-device connect failed, trying autoConnect (background connection)...", Category.Warn, Priority.None);
                            var cts3 = new System.Threading.CancellationTokenSource(30000);
                            var autoParams = new Plugin.BLE.Abstractions.ConnectParameters(autoConnect: true);
                            await _adapter.ConnectToDeviceAsync(native, autoParams, cts3.Token);
                        }
                    }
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
        /// Disconnect + reconnect to give the stack a fresh GATT discovery state
        /// machine. The connect-time discovery result (empty or not) is stickied
        /// for the life of a connection on some stacks (Pixel/Broadcom, newer
        /// Android) - even native discoverServices() re-returns the cached empty
        /// result instantly - so a fresh connection is the only reliable way to
        /// force a real over-the-air re-discovery.
        /// </summary>
        private async Task ReconnectForFreshDiscovery(IDevice pgp)
        {
            try
            {
                _logger.Log("0 services cached - reconnecting to force a fresh over-the-air discovery...", Category.Info, Priority.None);
                if (_adapter.ConnectedDevices.Contains(pgp))
                    await _adapter.DisconnectDeviceAsync(pgp);
                await Task.Delay(1500);
                var cts = new System.Threading.CancellationTokenSource(20000);
                await _adapter.ConnectToDeviceAsync(pgp, new Plugin.BLE.Abstractions.ConnectParameters(), cts.Token);
                _logger.Log("Reconnected - waiting 3s for the peripheral to settle before retrying discovery...", Category.Info, Priority.None);
                await Task.Delay(3000);
            }
            catch (Exception ex)
            {
                _logger.Log($"Reconnect for fresh discovery failed (non fatal): {ex.Message}", Category.Warn, Priority.None);
            }
        }

        /// <summary>
        /// Force a real over-the-air GATT service discovery through the native
        /// BluetoothGatt (public API) - used as ground-truth diagnostics when the
        /// plugin still sees 0 services after a fresh connection. Everything is
        /// done via reflection (hierarchy walk for the internal _gatt field, no
        /// `as` casts on reflected Java objects) so it cannot silently no-op.
        /// </summary>
        private async Task ForceNativeDiscovery(IDevice device)
        {
            try
            {
                // Plugin.BLE.Android.Device keeps the native gatt in an internal
                // field; GetField does not flatten non-public base-class fields,
                // so walk the hierarchy explicitly.
                System.Reflection.FieldInfo gattField = null;
                for (var t = device.GetType(); t != null && gattField == null; t = t.BaseType)
                    gattField = t.GetField("_gatt",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
                var gatt = gattField?.GetValue(device);
                _logger.Log($"Native gatt diag: deviceType={device.GetType().FullName} fieldFound={gattField != null} gattType={gatt?.GetType().FullName ?? "null"}", Category.Info, Priority.None);
                if (gatt == null)
                {
                    _logger.Log("Native discovery skipped: gatt not accessible.", Category.Warn, Priority.None);
                    return;
                }
                _logger.Log("Forcing native service discovery (waiting 2.5s for the peripheral to settle)...", Category.Info, Priority.None);
                await Task.Delay(2500);
                var discover = gatt.GetType().GetMethod("DiscoverServices");
                bool started = (bool)discover.Invoke(gatt, null);
                _logger.Log($"Native discoverServices() started: {started}.", Category.Info, Priority.None);
                var servicesProp = gatt.GetType().GetProperty("Services");
                for (int i = 0; i < 16; i++)
                {
                    await Task.Delay(500);
                    var svcs = servicesProp?.GetValue(gatt) as System.Collections.IList;
                    int n = svcs?.Count ?? 0;
                    if (n > 0)
                    {
                        var uuids = new List<string>();
                        foreach (var s in svcs)
                            uuids.Add(s.GetType().GetProperty("Uuid")?.GetValue(s)?.ToString() ?? "?");
                        _logger.Log($"Native discovery found {n} services: {string.Join(", ", uuids)}", Category.Info, Priority.None);
                        return;
                    }
                }
                _logger.Log("Native discovery finished: still 0 services after 8s.", Category.Warn, Priority.None);
            }
            catch (Exception ex)
            {
                _logger.Log($"Native discovery failed (non fatal): {ex.Message}", Category.Warn, Priority.None);
            }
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
                        _charCache.TryRemove(charUuid, out _); // evict stale characteristic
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
                        _logger.Log($"Read {charUuid}: status={readResult} len={data?.Length ?? -1}", Category.Debug, Priority.None);
                        if (readResult == 0) return data;
                        // 5 = GATT_INSUFFICIENT_AUTHENTICATION, 15 = GATT_INSUFFICIENT_ENCRYPTION:
                        // the characteristic needs an encrypted (bonded) link.
                        if (readResult == 5 || readResult == 15)
                            throw new Exception($"Characteristic {charUuid} requires pairing (status {readResult})");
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