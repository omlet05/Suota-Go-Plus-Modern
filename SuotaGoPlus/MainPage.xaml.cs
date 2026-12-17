using Prism.Navigation;
using Microsoft.Maui.Controls;

namespace suota_pgp
{
    public partial class MainPage : ContentPage, INavigatingAware
    {
        private readonly ConnectView _connectView;
        private readonly DeviceInfoView _deviceInfoView;

        public MainPage()
        {
            InitializeComponent();
            _connectView = new ConnectView();
            _deviceInfoView = new DeviceInfoView();
            VersionLabel.Text = "v" + Microsoft.Maui.ApplicationModel.AppInfo.Current.VersionString;
            Host.Content = _connectView;
            TabPatch.FontAttributes = FontAttributes.Bold;
        }

        private void OnTabPatch(object sender, System.EventArgs e)
        {
            VersionLabel.Text = "v" + Microsoft.Maui.ApplicationModel.AppInfo.Current.VersionString;
            Host.Content = _connectView;
            TabPatch.FontAttributes = FontAttributes.Bold;
            TabKey.FontAttributes = FontAttributes.None;
        }

        private void OnTabKey(object sender, System.EventArgs e)
        {
            Host.Content = _deviceInfoView;
            TabKey.FontAttributes = FontAttributes.Bold;
            TabPatch.FontAttributes = FontAttributes.None;
        }

        public void OnNavigatingTo(INavigationParameters parameters)
        {
            (_connectView.BindingContext as INavigatingAware)?.OnNavigatingTo(parameters);
            (_deviceInfoView.BindingContext as INavigatingAware)?.OnNavigatingTo(parameters);
        }
    }
}
