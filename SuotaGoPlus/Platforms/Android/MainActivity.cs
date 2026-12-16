using System;
using System.Collections.Generic;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Widget;
using AndroidX.Core.App;
using AndroidX.Core.Content;
using Microsoft.Maui;
using suota_pgp.Model;

namespace suota_pgp.Droid
{
    [Activity(Label = "Suota Go+", Theme = "@style/Maui.SplashTheme", MainLauncher = true,
        ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode)]
    public class MainActivity : MauiAppCompatActivity
    {
        private const int RequestCodePermissions = 1001;

        /// <summary>Current activity, used by NotifyManager for dialogs.</summary>
        public static MainActivity Instance { get; private set; }

        protected override void OnCreate(Bundle savedInstanceState)
        {
            base.OnCreate(savedInstanceState);
            Instance = this;
        }

        protected override void OnResume()
        {
            base.OnResume();
            VerifyPermissions();
        }

        private PermissionState ComputeState()
        {
            var state = new PermissionState();
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                // BLE scan uses BLUETOOTH_SCAN neverForLocation -> no location permission needed
                state.LocationAuthorized = true;
                // app-specific external dir needs no storage permission on API 33+
                state.StorageAuthorized = OperatingSystem.IsAndroidVersionAtLeast(33)
                    || ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.ReadExternalStorage) == Permission.Granted;
            }
            else
            {
                state.LocationAuthorized = ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.AccessFineLocation) == Permission.Granted;
                state.StorageAuthorized = ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.WriteExternalStorage) == Permission.Granted;
            }
            return state;
        }

        private void VerifyPermissions()
        {
            var toRequest = new List<string>();

            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                if (ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.BluetoothScan) != Permission.Granted)
                    toRequest.Add(Android.Manifest.Permission.BluetoothScan);
                if (ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.BluetoothConnect) != Permission.Granted)
                    toRequest.Add(Android.Manifest.Permission.BluetoothConnect);
                if (!OperatingSystem.IsAndroidVersionAtLeast(33)
                    && ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.ReadExternalStorage) != Permission.Granted)
                    toRequest.Add(Android.Manifest.Permission.ReadExternalStorage);
            }
            else
            {
                if (ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.AccessFineLocation) != Permission.Granted)
                    toRequest.Add(Android.Manifest.Permission.AccessFineLocation);
                if (ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.WriteExternalStorage) != Permission.Granted)
                    toRequest.Add(Android.Manifest.Permission.WriteExternalStorage);
            }

            if (toRequest.Count > 0)
            {
                ActivityCompat.RequestPermissions(this, toRequest.ToArray(), RequestCodePermissions);
                return; // state published in OnRequestPermissionsResult
            }

            PublishState();
        }

        public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
        {
            base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
            if (requestCode == RequestCodePermissions)
                PublishState();
        }

        private void PublishState()
        {
            var state = ComputeState();
            if (!state.LocationAuthorized || !state.StorageAuthorized)
            {
                Toast.MakeText(this, "Please enable Bluetooth/location/storage permissions to use this app.", ToastLength.Long).Show();
            }
            ((App)Microsoft.Maui.Controls.Application.Current)?.SetPermissionState(state);
        }
    }
}
