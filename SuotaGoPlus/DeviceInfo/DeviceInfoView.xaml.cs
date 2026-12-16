
using Microsoft.Maui.Controls;

namespace suota_pgp
{
	public partial class DeviceInfoView : ContentPage
	{
		public DeviceInfoView()
		{
			InitializeComponent();
			BindingContext = Prism.PrismApplication.Instance.Container.Resolve<DeviceInfoViewModel>();
		}
	}
}