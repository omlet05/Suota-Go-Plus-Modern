using Microsoft.Maui.Controls;
using System;

namespace suota_pgp
{
	public partial class SuotaView : ContentPage
	{
		public SuotaView()
		{
			InitializeComponent();
			BindingContext = Prism.PrismApplication.Instance.Container.Resolve<SuotaViewModel>();
		}

		// Manual exit from the flashing page (auto-close also happens on success).
		private async void OnCloseClicked(object sender, EventArgs e)
		{
			try
			{
				var nav = Prism.PrismApplication.Instance.Container.Resolve<Prism.Navigation.INavigationService>();
				await nav.GoBackAsync();
			}
			catch { }
		}
	}
}