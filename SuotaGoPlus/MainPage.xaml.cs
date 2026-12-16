using Prism.Navigation;
using Microsoft.Maui.Controls;

namespace suota_pgp
{
    public partial class MainPage : TabbedPage, INavigatingAware
    {
        public MainPage()
        {
            InitializeComponent();
        }

        public void OnNavigatingTo(INavigationParameters parameters)
        {
            foreach (var child in Children)
            {
                (child as INavigatingAware)?.OnNavigatingTo(parameters);
                (child?.BindingContext as INavigatingAware)?.OnNavigatingTo(parameters);
            }
        }
    }
}
