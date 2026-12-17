using Android.Bluetooth;
using Android.Content;
using System;

namespace suota_pgp.Droid.Services
{
    /// <summary>
    /// Watches bond / adapter / pairing broadcasts for one target MAC while the app
    /// performs an in-app pairing (createBond) with a patched Go+.
    /// Bond states are plain ints (BOND_NONE=10, BOND_BONDING=11, BOND_BONDED=12).
    /// </summary>
    internal class BondReceiver : BroadcastReceiver
    {
        public const int BondNone = 10;
        public const int BondBonding = 11;
        public const int BondBonded = 12;

        public string TargetMac;
        public Action<string> Log;

        public volatile bool Bonded;
        public volatile bool BondFailed;
        public volatile bool PairingRequested;

        public override void OnReceive(Context context, Intent intent)
        {
            if (intent?.Action == null) return;
            try
            {
                switch (intent.Action)
                {
                    case BluetoothDevice.ActionBondStateChanged:
                        {
                            var dev = intent.GetParcelableExtra(BluetoothDevice.ExtraDevice, Java.Lang.Class.FromType(typeof(BluetoothDevice))) as BluetoothDevice;
                            if (dev == null || !string.Equals(dev.Address, TargetMac, StringComparison.OrdinalIgnoreCase))
                                return;
                            int state = intent.GetIntExtra(BluetoothDevice.ExtraBondState, -1);
                            Log?.Invoke($"[pair] bond state {dev.Address} -> {state}");
                            if (state == BondBonded) Bonded = true;
                            if (state == BondNone) BondFailed = true;
                            break;
                        }
                    case BluetoothAdapter.ActionStateChanged:
                        {
                            int st = intent.GetIntExtra(BluetoothAdapter.ExtraState, -1);
                            Log?.Invoke($"[pair] bluetooth adapter state -> {st}");
                            break;
                        }
                    case BluetoothDevice.ActionPairingRequest:
                        {
                            var dev = intent.GetParcelableExtra(BluetoothDevice.ExtraDevice, Java.Lang.Class.FromType(typeof(BluetoothDevice))) as BluetoothDevice;
                            if (dev == null || !string.Equals(dev.Address, TargetMac, StringComparison.OrdinalIgnoreCase))
                                return;
                            PairingRequested = true;
                            int variant = intent.GetIntExtra(BluetoothDevice.ExtraPairingVariant, -1);
                            Log?.Invoke($"[pair] PAIRING REQUEST for {dev.Address} variant={variant} - auto-confirming");
                            try
                            {
                                dev.SetPairingConfirmation(true);
                                try { this.Class.GetMethod("abortBroadcast", (Java.Lang.Class[])null)?.Invoke(this, null); } catch { }
                                Log?.Invoke("[pair] pairing auto-confirmed (Just Works)");
                            }
                            catch (Exception e)
                            {
                                Log?.Invoke("[pair] SetPairingConfirmation failed: " + e.Message);
                            }
                            break;
                        }
                }
            }
            catch (Exception e)
            {
                Log?.Invoke("[pair] receiver error: " + e.Message);
            }
        }
    }
}
