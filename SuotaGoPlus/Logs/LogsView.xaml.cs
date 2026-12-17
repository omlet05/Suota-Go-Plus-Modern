using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using System.Collections.ObjectModel;
using Prism.Logging;

namespace suota_pgp
{
    public partial class LogsView : ContentView
    {
        public ObservableCollection<string> Lines { get; } = new ObservableCollection<string>();

        public LogsView()
        {
            InitializeComponent();
            BindingContext = this;
            DebugLogger.LogReceived += OnLog;
        }

        private void OnClear(object sender, System.EventArgs e) => Lines.Clear();

        private void OnLog(string line)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                Lines.Add(line);
                if (Lines.Count > 800) Lines.RemoveAt(0);
                // auto-scroll to bottom
                if (LogList != null && Lines.Count > 0)
                    LogList.ScrollTo(Lines.Count - 1);
            });
        }
    }
}
