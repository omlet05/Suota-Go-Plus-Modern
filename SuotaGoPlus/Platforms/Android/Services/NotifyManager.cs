using Android.App;
using Android.Widget;
using Microsoft.Maui.ApplicationModel;

namespace suota_pgp.Droid.Services
{
    internal class NotifyManager : INotifyManager
    {
        public NotifyManager()
        {
        }

        private static Android.Content.Context Ctx => Droid.MainActivity.Instance ?? Android.App.Application.Context;

        /// <summary>
        /// Show a long duration toast notification.
        /// </summary>
        public void ShowLongToast(string message)
        {
            MainThread.BeginInvokeOnMainThread(
                () => Toast.MakeText(Ctx, message, ToastLength.Long).Show());
        }

        /// <summary>
        /// Show a short duration toast notification.
        /// </summary>
        public void ShowShortToast(string message)
        {
            MainThread.BeginInvokeOnMainThread(
                () => Toast.MakeText(Ctx, message, ToastLength.Short).Show());
        }

        /// <summary>
        /// Show an information dialog box.
        /// </summary>
        public void ShowDialogInfoBox(string message)
        {
            MainThread.BeginInvokeOnMainThread(
                () => new AlertDialog.Builder(Ctx)
                     .SetMessage(message)
                     .SetPositiveButton("OK", (sender, e) => { })
                     .Show());
        }

        /// <summary>
        /// Show an error dialog box.
        /// </summary>
        public void ShowDialogErrorBox(string message)
        {
            MainThread.BeginInvokeOnMainThread(
                () => new AlertDialog.Builder(Ctx)
                     .SetMessage(message)
                     .SetTitle("Error")
                     .SetPositiveButton("OK", (sender, e) => { })
                     .Show());
        }
    }
}
