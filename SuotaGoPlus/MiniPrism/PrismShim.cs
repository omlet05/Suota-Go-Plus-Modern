// Minimal Prism-compatible shim (Prism.* namespaces) so the original
// Xamarin.Forms/Prism code compiles unchanged on .NET MAUI without the
// (EOL) Prism.Forms packages. Only the surface used by this app is implemented.
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Input;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.ApplicationModel;

namespace Prism.Logging
{
    public enum Category { Debug, Info, Warn, Exception }
    public enum Priority { None, Low, Medium, High }
    public interface ILoggerFacade { void Log(string message, Category category, Priority priority); }
    public class DebugLogger : ILoggerFacade
    {
        /// <summary>Raised on every log line (any thread); UI subscribers should marshal to the main thread.</summary>
        public static event Action<string> LogReceived;

        public void Log(string message, Category category, Priority priority)
        {
            var line = $"{DateTime.Now:HH:mm:ss.fff} [{category}] {message}";
            System.Diagnostics.Debug.WriteLine(line);
            try { Android.Util.Log.Info("SUOTA_APP", line); } catch { }
            try { LogReceived?.Invoke(line); } catch { }
        }
    }
}

namespace Prism.Mvvm
{
    public abstract class BindableBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected virtual bool SetProperty<T>(ref T storage, T value,
            [System.Runtime.CompilerServices.CallerMemberName] string propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(storage, value)) return false;
            storage = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
            return true;
        }
        protected void RaisePropertyChanged(string propertyName)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

namespace Prism.Commands
{
    public class DelegateCommand : ICommand
    {
        private readonly Action _execute;
        private readonly Func<bool> _canExecute;
        public DelegateCommand(Action execute) : this(execute, null) { }
        public DelegateCommand(Action execute, Func<bool> canExecute)
        { _execute = execute ?? throw new ArgumentNullException(nameof(execute)); _canExecute = canExecute; }
        public event EventHandler CanExecuteChanged;
        public bool CanExecute(object parameter) => _canExecute?.Invoke() ?? true;
        public void Execute(object parameter) => _execute();
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}

namespace Prism.Events
{
    public enum ThreadOption { PublisherThread, UIThread, BackgroundThread }

    public class PubSubEvent
    {
        private event Action Handlers;
        public virtual void Subscribe(Action action, ThreadOption threadOption = ThreadOption.PublisherThread, bool keepSubscriberReferenceAlive = false)
            => Handlers += action;
        public virtual void Publish()
            => MainThread.BeginInvokeOnMainThread(() => Handlers?.Invoke());
    }

    public class PubSubEvent<TPayload>
    {
        private event Action<TPayload> Handlers;
        public virtual void Subscribe(Action<TPayload> action, ThreadOption threadOption = ThreadOption.PublisherThread, bool keepSubscriberReferenceAlive = false)
            => Handlers += action;
        public virtual void Publish(TPayload payload)
            => MainThread.BeginInvokeOnMainThread(() => Handlers?.Invoke(payload));
    }

    public interface IEventAggregator { TEventType GetEvent<TEventType>() where TEventType : new(); }

    public class EventAggregator : IEventAggregator
    {
        private readonly Dictionary<Type, object> _events = new Dictionary<Type, object>();
        public TEventType GetEvent<TEventType>() where TEventType : new()
        {
            if (!_events.TryGetValue(typeof(TEventType), out var e))
            {
                e = new TEventType();
                _events[typeof(TEventType)] = e;
            }
            return (TEventType)e;
        }
    }
}

namespace Prism.Navigation
{
    public interface INavigationParameters : IEnumerable<KeyValuePair<string, object>> { }

    public class NavigationParameters : Dictionary<string, object>, INavigationParameters { }

    public interface INavigationAware
    {
        void OnNavigatedFrom(INavigationParameters parameters);
        void OnNavigatedTo(INavigationParameters parameters);
    }

    public interface INavigatingAware
    {
        void OnNavigatingTo(INavigationParameters parameters);
    }

    public interface INavigationService
    {
        Task NavigateAsync(string name);
        Task GoBackAsync(INavigationParameters parameters = null);
    }

    public class NavigationService : INavigationService
    {
        private readonly Prism.Ioc.MiniContainer _container;
        public NavigationService(Prism.Ioc.MiniContainer container) { _container = container; }

        // NOTE: must stay synchronous — it is called from the App constructor where
        // no SynchronizationContext exists yet; an await here would drop the
        // continuation on a thread-pool thread and MainPage would never be set.
        public Task NavigateAsync(string name)
        {
            var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return Task.CompletedTask;

            if (parts.Length > 1 && parts[0] == nameof(NavigationPage))
            {
                // "NavigationPage/MainPage": wrap the target page in a NavigationPage
                var inner = _container.ResolvePage(parts[1]);
                Android.Util.Log.Info("PRISMSHIM", "NavigateAsync: resolved " + parts[1]);
                var root = new NavigationPage(inner);
                PrismApplication.PendingMainPage = root;
                if (Application.Current != null)
                    Application.Current.MainPage = root;
                return Task.CompletedTask;
            }

            var page = _container.ResolvePage(parts[0]);
            var main = Application.Current?.MainPage;
            if (main is NavigationPage nav)
                _ = nav.PushAsync(page); // fire and forget, we are on the UI thread here
            else
            {
                PrismApplication.PendingMainPage = page;
                if (Application.Current != null)
                    Application.Current.MainPage = page;
            }
            return Task.CompletedTask;
        }

        public async Task GoBackAsync(INavigationParameters parameters = null)
        {
            if (Application.Current?.MainPage?.Navigation?.NavigationStack.Count > 1)
                await Application.Current.MainPage.Navigation.PopAsync();
        }
    }
}

namespace Prism.Ioc
{
    public interface IContainerRegistry
    {
        void RegisterSingleton<TService, TImpl>() where TImpl : class, TService;
        void RegisterInstance<TService>(TService instance);
        void RegisterForNavigation<T>() where T : Page;
    }

    public interface IContainerExtension { T Resolve<T>(); }

    public class MiniContainer : IContainerRegistry, IContainerExtension
    {
        private readonly Dictionary<Type, Func<object>> _singletons = new Dictionary<Type, Func<object>>();
        private readonly Dictionary<Type, object> _instances = new Dictionary<Type, object>();
        private readonly Dictionary<string, Type> _pages = new Dictionary<string, Type>();

        public void RegisterSingleton<TService, TImpl>() where TImpl : class, TService
            => _singletons[typeof(TService)] = () => Resolve(typeof(TImpl));
        public void RegisterInstance<TService>(TService instance) => _instances[typeof(TService)] = instance;
        public void RegisterForNavigation<T>() where T : Page => _pages[typeof(T).Name] = typeof(T);

        public T Resolve<T>() => (T)Resolve(typeof(T));

        public object Resolve(Type type)
        {
            if (_instances.TryGetValue(type, out var inst)) return inst;
            if (_singletons.TryGetValue(type, out var factory))
            {
                // TRUE singleton: cache the created instance under the service type
                // so every later resolve returns the same object. The old code never
                // cached anything (it checked the concrete impl type against a map
                // keyed by service type, which always missed), so EVERY resolve
                // built a new instance - the app ended up with 4+ BleManager
                // instances all subscribed to the same adapter events (quadrupled
                // logs, split device caches, connection interference).
                var created = factory();
                _instances[type] = created;
                return created;
            }
            // concrete class: construct with constructor injection (not cached)
            var impl = type.IsInterface || type.IsAbstract ? throw new InvalidOperationException($"No registration for {type}") : type;
            var ctor = impl.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
            var args = ctor.GetParameters().Select(p => Resolve(p.ParameterType)).ToArray();
            return ctor.Invoke(args);
        }

        public Page ResolvePage(string name)
        {
            if (!_pages.TryGetValue(name, out var pageType))
                throw new InvalidOperationException($"Page not registered: {name}");
            Page page;
            try { page = (Page)Activator.CreateInstance(pageType); }
            catch (Exception ex)
            {
                Android.Util.Log.Error("PRISMSHIM", $"ResolvePage({name}) failed: " + ex);
                throw;
            }
            // ViewModelLocator convention: ConnectView -> ConnectViewModel
            var vmName = pageType.Name.EndsWith("View") ? pageType.Name + "Model" : null;
            if (vmName != null)
            {
                var vmType = pageType.Namespace == null ? null : Type.GetType($"{pageType.Namespace}.{vmName}, {pageType.Assembly.FullName}");
                if (vmType != null) page.BindingContext = Resolve(vmType);
            }
            (page.BindingContext as Prism.Navigation.INavigatingAware)?.OnNavigatingTo(new Prism.Navigation.NavigationParameters());
            (page.BindingContext as Prism.Navigation.INavigationAware)?.OnNavigatedTo(new Prism.Navigation.NavigationParameters());
            (page as Prism.Navigation.INavigatingAware)?.OnNavigatingTo(new Prism.Navigation.NavigationParameters());
            return page;
        }
    }
}

namespace Prism
{
    public interface IPlatformInitializer
    {
        void RegisterTypes(Prism.Ioc.IContainerRegistry containerRegistry);
    }

    public abstract class PrismApplication : Application
    {
        public Prism.Ioc.IContainerExtension Container { get; }
        public Prism.Navigation.INavigationService NavigationService { get; }

        // Set by the NavigationService when it runs before Application.Current exists
        // (App constructor); consumed in CreateWindow.
        internal static Page PendingMainPage;

        // static handle for view constructors (Application.Current may still be null there)
        public static PrismApplication Instance { get; private set; }

        protected PrismApplication(IPlatformInitializer initializer = null)
        {
            Instance = this;
            Android.Util.Log.Info("PRISMSHIM", "PrismApplication ctor");
            var container = new Prism.Ioc.MiniContainer();
            container.RegisterInstance<Prism.Events.IEventAggregator>(new Prism.Events.EventAggregator());
            RegisterTypes(container);
            initializer?.RegisterTypes(container);
            var nav = new Prism.Navigation.NavigationService(container);
            container.RegisterInstance<Prism.Navigation.INavigationService>(nav);
            Container = container;
            NavigationService = nav;
            try { OnInitialized(); }
            catch (Exception ex) { Android.Util.Log.Error("PRISMSHIM", "OnInitialized failed: " + ex); }
            if (MainPage == null && PendingMainPage != null)
                MainPage = PendingMainPage;
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            Android.Util.Log.Info("PRISMSHIM", "CreateWindow: pending=" + (PendingMainPage != null) + " mainpage=" + (MainPage != null));
            var page = PendingMainPage ?? MainPage;
            if (page != null)
            {
                if (MainPage == null) MainPage = page;
                return new Window(page);
            }
            return base.CreateWindow(activationState);
        }

        protected virtual void RegisterTypes(Prism.Ioc.IContainerRegistry containerRegistry) { }
        protected virtual void OnInitialized() { }
    }
}

namespace Prism.Unity
{
    // marker so that `using Prism.Unity;` keeps compiling
    internal static class UnityNamespaceMarker { }
}
