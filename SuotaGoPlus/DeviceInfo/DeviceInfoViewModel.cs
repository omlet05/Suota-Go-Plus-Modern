using Prism.Commands;
using Prism.Events;
using suota_pgp.Model;
using suota_pgp.Services;
using System.Collections.ObjectModel;

namespace suota_pgp
{
    public class DeviceInfoViewModel : ViewModelBase
    {
        private IEventAggregator _aggregator;
        private IBleManager _bleManager;
        private IExtractorManager _extractManager;
        private IFileManager _fileService;
        private INotifyManager _notifyManager;
        private IStateManager _stateManager;

        private bool _isScanning;
        public bool IsScanning
        {
            get => _isScanning;
            set => SetProperty(ref _isScanning, value);
        }

        private AppState _appState;
        public AppState AppState
        {
            get => _appState;
            private set
            {
                if (SetProperty(ref _appState, value))
                {
                    GetDeviceInfoCommand.RaiseCanExecuteChanged();
                    RestoreCommand.RaiseCanExecuteChanged();
                    SaveCommand.RaiseCanExecuteChanged();
                    ScanCommand.RaiseCanExecuteChanged();
                    StopScanCommand.RaiseCanExecuteChanged();
                    PairCommand.RaiseCanExecuteChanged();
                }
            }
        }

        private ErrorState _errorState;
        public ErrorState ErrorState
        {
            get => _errorState;
            set
            {
                if (SetProperty(ref _errorState, value))
                {
                    GetDeviceInfoCommand.RaiseCanExecuteChanged();
                    RestoreCommand.RaiseCanExecuteChanged();
                    SaveCommand.RaiseCanExecuteChanged();
                    ScanCommand.RaiseCanExecuteChanged();
                    StopScanCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public ObservableCollection<GoPlus> Devices { get; private set; }

        private GoPlus _selectedDevice;
        public GoPlus SelectedDevice
        {
            get => _selectedDevice;
            set
            {
                if (SetProperty(ref _selectedDevice, value))
                {
                    GetDeviceInfoCommand.RaiseCanExecuteChanged();
                    PairCommand.RaiseCanExecuteChanged();
                    RestoreCommand.RaiseCanExecuteChanged();
                    SaveCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public DelegateCommand GetDeviceInfoCommand { get; private set; }

        public DelegateCommand PairCommand { get; private set; }

        public DelegateCommand RestoreCommand { get; private set; }

        public DelegateCommand SaveCommand { get; private set; }

        public DelegateCommand ScanCommand { get; private set; }

        public DelegateCommand StopScanCommand { get; private set; }

        public DeviceInfoViewModel(IEventAggregator aggregator,
                                   IBleManager bleService,
                                   IExtractorManager extractManager,
                                   IFileManager fileService,
                                   INotifyManager notifyManager,
                                   IStateManager stateManager)
        {
            _aggregator = aggregator;
            _bleManager = bleService;
            _extractManager = extractManager;
            _fileService = fileService;
            _notifyManager = notifyManager;
            _stateManager = stateManager;

            Devices = new ObservableCollection<GoPlus>();

            GetDeviceInfoCommand = new DelegateCommand(GetDeviceInfo, GetDeviceInfoCanExecute);
            PairCommand = new DelegateCommand(Pair, PairCanExecute);
            RestoreCommand = new DelegateCommand(Restore, RestoreCanExecute);
            SaveCommand = new DelegateCommand(Save, SaveCanExecute);
            ScanCommand = new DelegateCommand(Scan, ScanCanExecute);
            StopScanCommand = new DelegateCommand(StopScan, StopScanCanExecute);

            AppState = stateManager.State;
            ErrorState = stateManager.ErrorState;

            _aggregator.GetEvent<PrismEvents.AppStateChangedEvent>().Subscribe(OnAppStateChanged, ThreadOption.UIThread);
            _aggregator.GetEvent<PrismEvents.GoPlusFoundEvent>().Subscribe(OnGoPlusFound, ThreadOption.UIThread);
            _aggregator.GetEvent<PrismEvents.ErrorStateChangedEvent>().Subscribe(OnErrorStateChanged, ThreadOption.UIThread);
            _aggregator.GetEvent<PrismEvents.RestoreCompleteEvent>().Subscribe(OnRestoreComplete, ThreadOption.UIThread);
        }

        private void Clear()
        {
            SelectedDevice = null;
            Devices.Clear();
        }

        private async void GetDeviceInfo()
        {
            await _extractManager.GetDeviceInfo(SelectedDevice);
            SaveCommand.RaiseCanExecuteChanged();
        }

        private async void Pair()
        {
            if (SelectedDevice == null)
                return;
            if (_stateManager.State == AppState.Scanning)
            {
                _bleManager.StopScan();
                await System.Threading.Tasks.Task.Delay(1000);
            }
            if (_stateManager.State != AppState.Idle)
                return;
            _stateManager.State = AppState.Getting;
            try
            {
                bool ok = await _bleManager.EnsureBondedAsync(SelectedDevice);
                if (ok)
                    _notifyManager.ShowShortToast("Paired with " + SelectedDevice.Name);
                else
                    _notifyManager.ShowDialogErrorBox("Pairing failed - check the logs panel and try again.");
            }
            finally
            {
                _stateManager.State = AppState.Idle;
            }
        }

        private bool PairCanExecute()
        {
            return (AppState == AppState.Idle || AppState == AppState.Scanning) &&
                   !ErrorState.HasFlag(ErrorState.BluetoothDisabled) &&
                   SelectedDevice != null;
        }

        private bool GetDeviceInfoCanExecute()
        {
            return AppState == AppState.Idle && 
                   !ErrorState.HasFlag(ErrorState.BluetoothDisabled) &&
                   !ErrorState.HasFlag(ErrorState.LocationUnauthorized) &&
                   SelectedDevice != null;
        }

        private void Save()
        {
            _fileService.Save(SelectedDevice);
        }

        private bool SaveCanExecute()
        {
            return AppState == AppState.Idle &&
                   !ErrorState.HasFlag(ErrorState.StorageUnauthorized) &&
                   SelectedDevice != null &&
                   SelectedDevice.IsComplete;
        }

        private void Scan()
        {
            Clear();
            IsScanning = true;
            _bleManager.Scan();
        }

        private bool ScanCanExecute()
        {
            return AppState == AppState.Idle &&
                   !ErrorState.HasFlag(ErrorState.BluetoothDisabled) &&
                   !ErrorState.HasFlag(ErrorState.LocationUnauthorized);
        }

        private void StopScan()
        {
            _bleManager.StopScan();
        }

        private bool StopScanCanExecute()
        {
            return AppState == AppState.Scanning &&
                   !ErrorState.HasFlag(ErrorState.BluetoothDisabled) &&
                   !ErrorState.HasFlag(ErrorState.LocationUnauthorized);
        }

        private void Restore()
        {
            _extractManager.RestoreDevice(SelectedDevice);
        }

        private bool RestoreCanExecute()
        {
            return AppState == AppState.Idle &&
                   !ErrorState.HasFlag(ErrorState.BluetoothDisabled) &&
                   !ErrorState.HasFlag(ErrorState.LocationUnauthorized) &&
                   SelectedDevice != null;
        }

        #region Events

        private void OnAppStateChanged(AppState state)
        {
            AppState = state;
        }

        private void OnErrorStateChanged(ErrorState state)
        {
            ErrorState = state;
        }

        private void OnGoPlusFound(GoPlus pgp)
        {
            if (AppState == AppState.Scanning && pgp != null)
            {
                // same physical device advertises repeatedly: keep one entry per MAC
                foreach (var d in Devices)
                    if (string.Equals(d.BtAddress, pgp.BtAddress, System.StringComparison.OrdinalIgnoreCase))
                        return;
                Devices.Add(pgp);
            }
        }

        private void OnRestoreComplete()
        {
            Clear();
        }

        #endregion
    }
}
