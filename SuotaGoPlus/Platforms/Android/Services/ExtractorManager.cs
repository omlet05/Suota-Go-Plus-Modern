using Prism.Events;
using Prism.Logging;
using Prism.Mvvm;
using suota_pgp.Model;
using suota_pgp.Services;
using System;
using System.Threading.Tasks;

namespace suota_pgp.Droid.Services
{
    internal class ExtractorManager : BindableBase, IExtractorManager
    {
        private IBleManager _bleManager;
        private IEventAggregator _aggregator;
        private ILoggerFacade _logger;
        private INotifyManager _notifyManager;
        private IStateManager _stateManager;

        private GoPlus _device;

        public ExtractorManager(IBleManager bleManager,
                                IEventAggregator aggregator,
                                ILoggerFacade logger,
                                INotifyManager notifyManager,
                                IStateManager stateManager)
        {
            _bleManager = bleManager;
            _aggregator = aggregator;
            _logger = logger;
            _notifyManager = notifyManager;
            _stateManager = stateManager;

            _aggregator.GetEvent<PrismEvents.CharacteristicUpdatedEvent>().Subscribe(OnCharacteristicNotify, ThreadOption.UIThread);
        }

        /// <summary>
        /// Get the GO+ key and blob.
        /// </summary>
        /// <returns>Async task to await.</returns>
        public async Task GetDeviceInfo(GoPlus device)
        {
            if (device == null)
            {
                throw new ArgumentNullException("device");
            }

            if (_stateManager.State == AppState.Scanning)
            {
                _logger.Log("Extract: stopping scan first...", Category.Info, Priority.None);
                _bleManager.StopScan();
                await Task.Delay(1000);
            }

            if (_stateManager.State != AppState.Idle)
                return;

            try
            {
                _stateManager.State = AppState.Getting;

                // First try WITHOUT bonding: the patched extractor firmware may expose
                // the keys unencrypted. On this Android 17 beta the BT stack can crash
                // mid-pairing, so avoid pairing unless the read actually requires it.
                _logger.Log("Extract: connecting (no pairing yet)...", Category.Info, Priority.None);
                await _bleManager.ConnectDevice(device);

                try
                {
                    await ReadKeys(device);
                }
                catch (Exception readEx)
                {
                    _logger.Log($"Extract: read without bond failed ({readEx.Message}) - pairing first...", Category.Warn, Priority.None);
                    try { await _bleManager.DisconnectDevice(device); } catch { }

                    bool bonded = await _bleManager.EnsureBondedAsync(device);
                    if (!bonded)
                        throw new Exception("Pairing failed - could not bond with the device. Check the logs.");

                    _logger.Log("Extract: bonded, reconnecting...", Category.Info, Priority.None);
                    await _bleManager.ConnectDevice(device);
                    await ReadKeys(device);
                }

                await _bleManager.DisconnectDevice(device);
            }
            catch (Exception e)
            {
                _logger.Log($"Extract failed: {e}", Category.Exception, Priority.High);
                _notifyManager.ShowDialogInfoBox($"Unable to get Device Information. Please try again. Error: {e.Message}");
            }
            finally
            {
                _stateManager.State = AppState.Idle;
            }
        }

        private async Task ReadKeys(GoPlus device)
        {
            _logger.Log("Extract: reading device key...", Category.Info, Priority.None);
            byte[] key = await _bleManager.ReadCharacteristic(device, Constants.DeviceKeyCharacteristicUuid);
            device.DeviceKey = Helper.ByteArrayToString(key);
            _logger.Log("Extract: key=" + Helper.ByteArrayToString(key), Category.Info, Priority.None);

            byte[] blob = await _bleManager.ReadCharacteristic(device, Constants.BlobKeyCharacteristicUuid);
            _logger.Log("Extract: blob len=" + (blob?.Length ?? -1), Category.Info, Priority.None);
            device.BlobKey = Helper.ByteArrayToString(blob);
        }

        /// <summary>
        /// Restore the Original PGP Firmware.
        /// </summary>
        /// <param name="device"></param>
        /// <returns></returns>
        public async Task RestoreDevice(GoPlus device)
        {
            _device = device ?? throw new ArgumentNullException("device");

            if (_stateManager.State != AppState.Idle)
                return;

            try
            {
                _stateManager.State = AppState.Restoring;

                // Restore characteristic is PERM(WR, ENABLE) - unencrypted, no bond needed.
                await _bleManager.ConnectDevice(device);

                await _bleManager.NotifyRegister(device, Constants.RestoreCharacteristicStatusUuid);

                await _bleManager.WriteCharacteristic(device, Constants.RestoreCharacteristicUuid, (byte)0x01);
            }
            catch (Exception e)
            {
                _notifyManager.ShowDialogInfoBox($"Unable to restore. Error: {e.Message}");
                _stateManager.State = AppState.Idle;
            }
        }

        private async void FinishRestore()
        {
            await _bleManager.NotifyUnregister(_device, Constants.RestoreCharacteristicStatusUuid);

            await _bleManager.DisconnectDevice(_device);

            _stateManager.State = AppState.Idle;
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="charUpdate"></param>
        private void OnCharacteristicNotify(CharacteristicUpdate charUpdate)
        {
            if (charUpdate == null)
            {
                _logger.Log("Encountered null characteristic, ignoring", Category.Exception, Priority.High);
                return;
            }

            if (charUpdate.Uuid == Constants.RestoreCharacteristicStatusUuid)
            {
                int value = charUpdate.IntValue;
                _logger.Log($"Received value {value}", Category.Debug, Priority.None);

                if (value == 1)
                {
                    _notifyManager.ShowDialogInfoBox("Restore Complete, the device should automatically restart.");
                    _aggregator.GetEvent<PrismEvents.RestoreCompleteEvent>().Publish();
                }
                else
                {
                    _notifyManager.ShowDialogInfoBox($"Unable to restore. Returned value: {value}");
                }

                FinishRestore();
            }
        }
    }
}