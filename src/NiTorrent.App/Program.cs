using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;
using NiTorrent.App.Services.AppLifecycle;
using WinUIApplication = Microsoft.UI.Xaml.Application;

namespace NiTorrent.App;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        EarlyLifecycleLogger.Log($"Process start. Args={args.Length}");

        WinRT.ComWrappersSupport.InitializeComWrappers();

        var currentInstance = AppInstance.GetCurrent();
        var activationArgs = currentInstance.GetActivatedEventArgs();
        EarlyLifecycleLogger.Log($"Activation received: {ActivationLogFormatter.Describe(activationArgs)}");

        // Subscribe before publishing the key; redirections can arrive while the host is being built.
        var activationGate = new object();
        var pendingActivations = new Queue<AppActivationArguments>();
        pendingActivations.Enqueue(activationArgs);
        IActivationQueue? activationQueue = null;
        currentInstance.Activated += OnRedirectedActivation;

        try
        {
            var mainInstance = AppInstance.FindOrRegisterForKey("NiTorrent");
            EarlyLifecycleLogger.Log(mainInstance.IsCurrent
                ? "Single-instance result: primary instance"
                : "Single-instance result: secondary instance; redirecting activation");

            if (!mainInstance.IsCurrent)
            {
                mainInstance.RedirectActivationToAsync(activationArgs).GetAwaiter().GetResult();
                EarlyLifecycleLogger.Log("Activation redirected to primary instance; secondary process exiting");
                return;
            }

            WinUIApplication.Start(_ =>
            {
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                new App();
                AttachActivationQueue(App.GetService<IActivationQueue>());
            });
        }
        finally
        {
            currentInstance.Activated -= OnRedirectedActivation;
        }

        void OnRedirectedActivation(object? sender, AppActivationArguments redirectedArgs)
        {
            lock (activationGate)
            {
                if (activationQueue is null)
                    pendingActivations.Enqueue(redirectedArgs);
                else
                    activationQueue.Enqueue(redirectedArgs);
            }
        }

        void AttachActivationQueue(IActivationQueue queue)
        {
            lock (activationGate)
            {
                while (pendingActivations.TryDequeue(out var pending))
                    queue.Enqueue(pending);

                activationQueue = queue;
            }
        }
    }
}
