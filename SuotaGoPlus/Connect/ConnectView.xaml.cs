using Prism.Events;
using Microsoft.Maui.Controls;

namespace suota_pgp
{
    public partial class ConnectView : ContentPage
    {
        public ConnectView()
        {
            InitializeComponent();
            BindingContext = ((App)Microsoft.Maui.Controls.Application.Current).Container.Resolve<ConnectViewModel>();
        }
    }
}