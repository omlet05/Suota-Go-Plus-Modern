using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using System.Collections.ObjectModel;
using Prism.Commands;
using Prism.Logging;

namespace suota_pgp
{
    public partial class LogsView : ContentPage
    {
        public ObservableCollection<string> Lines { get; } = new ObservableCollection<string>();
        public DelegateCommand ClearCommand { get; }

        public LogsView()
        {
            InitializeComponent();
            BindingContext = this;
            ClearCommand = new DelegateCommand(() => Lines.Clear());
            DebugLogger.LogReceived += OnLog;
        }

        private void OnLog(string line)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                Lines.Add(line);
                if (Lines.Count > 800) Lines.RemoveAt(0);
            });
        }
    }
}
