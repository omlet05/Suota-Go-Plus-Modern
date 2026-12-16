using Microsoft.Maui.Controls;

namespace suota_pgp
{
	public partial class SuotaView : ContentPage
	{
		public SuotaView()
		{
			InitializeComponent();
			BindingContext = Prism.PrismApplication.Instance.Container.Resolve<SuotaViewModel>();
		}
	}
}