using System;
using Microsoft.Maui.Controls;
using Prism;
using Prism.Events;
using Prism.Ioc;
using Prism.Logging;
using suota_pgp.Model;
using suota_pgp.Services;

namespace suota_pgp
{
    public partial class App : PrismApplication
    {
        public App(IPlatformInitializer initializer = null) : base(initializer) { }

        protected override void OnInitialized()
        {
            InitializeComponent();
            try
            {
                NavigationService.NavigateAsync("NavigationPage/MainPage");
            }
            catch (Exception ex)
            {
                Android.Util.Log.Error("SUOTA_APP", "navigation failed: " + ex);
                MainPage = new ContentPage { Content = new Label { Text = "ERR: " + ex.Message } };
            }
            if (MainPage == null && Prism.PrismApplication.PendingMainPage != null)
                MainPage = Prism.PrismApplication.PendingMainPage;
        }

        protected override void RegisterTypes(IContainerRegistry containerRegistry)
        {
            containerRegistry.RegisterSingleton<ILoggerFacade, DebugLogger>();
            containerRegistry.RegisterInstance<Plugin.BLE.Abstractions.Contracts.IBluetoothLE>(Plugin.BLE.CrossBluetoothLE.Current);
            containerRegistry.RegisterSingleton<IBleManager, Droid.Services.BleManager>();
            containerRegistry.RegisterSingleton<IExtractorManager, Droid.Services.ExtractorManager>();
            containerRegistry.RegisterSingleton<IFileManager, Droid.Services.FileManager>();
            containerRegistry.RegisterSingleton<INotifyManager, Droid.Services.NotifyManager>();
            containerRegistry.RegisterSingleton<ISuotaManager, Droid.Services.SuotaManager>();
            containerRegistry.RegisterSingleton<IStateManager, Droid.Services.StateManager>();

            containerRegistry.RegisterForNavigation<Microsoft.Maui.Controls.NavigationPage>();
            containerRegistry.RegisterForNavigation<MainPage>();
            containerRegistry.RegisterForNavigation<DeviceInfoView>();
            containerRegistry.RegisterForNavigation<ConnectView>();
            containerRegistry.RegisterForNavigation<SuotaView>();
        }

        public void SetPermissionState(PermissionState state)
        {
            IEventAggregator aggregator = Container.Resolve<IEventAggregator>();
            aggregator.GetEvent<PrismEvents.PermissionStateChangedEvent>().Publish(state);
        }
    }
}
