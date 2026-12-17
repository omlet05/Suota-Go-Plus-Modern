using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Prism.Logging;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Threading;

namespace suota_pgp
{
    public partial class LogsView : ContentView
    {
        // Shared across all LogsView instances (main page + SUOTA/flashing page)
        // so every panel shows the same full log history.
        private static readonly ObservableCollection<string> SharedLines = new();
        private static int _subscribed;

        public ObservableCollection<string> Lines => SharedLines;

        public LogsView()
        {
            InitializeComponent();
            BindingContext = this;
            SharedLines.CollectionChanged += OnSharedLinesChanged;
            // Subscribe to the logger only once, no matter how many panels exist,
            // otherwise each line would be added once per panel.
            if (Interlocked.Exchange(ref _subscribed, 1) == 0)
                DebugLogger.LogReceived += OnLog;
        }

        private void OnClear(object sender, System.EventArgs e) => SharedLines.Clear();

        private static void OnLog(string line)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                SharedLines.Add(line);
                if (SharedLines.Count > 800) SharedLines.RemoveAt(0);
            });
        }

        private void OnSharedLinesChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            // auto-scroll this instance's list to bottom
            if (LogList != null && SharedLines.Count > 0)
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    try { LogList.ScrollTo(SharedLines.Count - 1); } catch { }
                });
        }
    }
}
