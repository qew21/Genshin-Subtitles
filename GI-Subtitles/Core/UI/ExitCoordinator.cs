using System;
using System.Threading.Tasks;

namespace GI_Subtitles.Core.UI
{
    // All admission and exit decisions run on the WPF dispatcher. Only the
    // synchronous file transaction runs on a worker, including any rollback.
    internal sealed class ExitCoordinator
    {
        internal static ExitCoordinator Current { get; } =
            new ExitCoordinator(() => System.Windows.Application.Current.Shutdown());

        private readonly Action _shutdown;
        private Task<bool> _publication;
        private TaskCompletionSource<bool> _decision;
        private bool _closing;

        internal ExitCoordinator(Action shutdown) => _shutdown = shutdown;

        internal bool ExitRequested => _closing || _decision != null;
        internal bool IsPublishing => _publication != null;

        // A queued updater may still fail to start. In that case callers
        // must reload the newly published pack and keep the UI usable.
        internal Task<bool> WillCloseAsync() => _decision?.Task ?? Task.FromResult(_closing);

        internal async Task<bool> PublishAsync(Action install)
        {
            // A download or a load-lock wait may finish after the exit request.
            if (ExitRequested) return false;
            if (IsPublishing) throw new InvalidOperationException("A language pack is already being installed.");

            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _publication = finished.Task;
            bool committed = false;
            try
            {
                await Task.Run(install);
                committed = true;
                return true;
            }
            finally
            {
                _publication = null;
                finished.SetResult(committed);
            }
        }

        internal async Task<bool> RequestAsync(Action beforeShutdown = null)
        {
            if (ExitRequested) return false;
            _decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                // Leave the app open on failure so the download handler can
                // show the original error and any recovery paths.
                if (_publication != null && !await _publication) return false;
                beforeShutdown?.Invoke();
                _closing = true;
                _shutdown();
                return true;
            }
            catch
            {
                _closing = false;
                throw;
            }
            finally
            {
                var decision = _decision;
                _decision = null;
                decision.SetResult(_closing);
            }
        }

        // Native window close can bypass the tray. Cancel it while an exit is
        // waiting, then allow the close raised by Application.Shutdown itself.
        internal bool TryCloseWindow()
        {
            if (ExitRequested) return _closing;
            if (IsPublishing) return false;
            _closing = true;
            return true;
        }
    }
}
