using System;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Widget;
using Microsoft.Maui;
using Microsoft.Maui.ApplicationModel;
using suota_pgp.Model;

namespace suota_pgp.Droid
{
    [Activity(Label = "Suota Go+", Theme = "@style/Maui.SplashTheme", MainLauncher = true,
        ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode)]
    public class MainActivity : MauiAppCompatActivity
    {
        private bool _requestedPermissions;

        protected override void OnCreate(Bundle savedInstanceState)
        {
            base.OnCreate(savedInstanceState);
            _requestedPermissions = false;
        }

        protected override void OnResume()
        {
            base.OnResume();
            VerifyPermissions();
        }

        private async void VerifyPermissions()
        {
            var state = new PermissionState();

            // API 31+: BLE scan uses BLUETOOTH_SCAN with neverForLocation -> no location permission needed
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                var bt = await Permissions.CheckStatusAsync<Permissions.Bluetooth>();
                state.LocationAuthorized = true; // not required on Android 12+
                if (bt != PermissionStatus.Granted && !_requestedPermissions)
                {
                    _requestedPermissions = true;
                    bt = await Permissions.RequestAsync<Permissions.Bluetooth>();
                }
                // storage: app-specific external dir needs no permission on API 33+
                state.StorageAuthorized = OperatingSystem.IsAndroidVersionAtLeast(33)
                    || await Permissions.CheckStatusAsync<Permissions.StorageWrite>() == PermissionStatus.Granted;
            }
            else
            {
                var location = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
                state.LocationAuthorized = location == PermissionStatus.Granted;
                var storage = await Permissions.CheckStatusAsync<Permissions.StorageWrite>();
                state.StorageAuthorized = storage == PermissionStatus.Granted;

                if ((!state.LocationAuthorized || !state.StorageAuthorized) && !_requestedPermissions)
                {
                    _requestedPermissions = true;
                    if (!state.LocationAuthorized)
                        await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
                    if (!state.StorageAuthorized)
                        await Permissions.RequestAsync<Permissions.StorageWrite>();
                    state.LocationAuthorized = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>() == PermissionStatus.Granted;
                    state.StorageAuthorized = await Permissions.CheckStatusAsync<Permissions.StorageWrite>() == PermissionStatus.Granted;
                }
            }

            if (!state.LocationAuthorized || !state.StorageAuthorized)
            {
                Toast.MakeText(this, "Please enable Bluetooth/location/storage permissions to use this app.", ToastLength.Long).Show();
            }

            ((App)Microsoft.Maui.Controls.Application.Current)?.SetPermissionState(state);
        }
    }
}
