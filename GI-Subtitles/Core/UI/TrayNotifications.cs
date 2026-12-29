using System;
using System.Collections.Generic;

namespace GI_Subtitles.Core.UI
{
    // NotifyIcon reports clicks without a notification ID. Don't publish a
    // second balloon while the first one can still receive a click.
    internal sealed class TrayNotifications
    {
        private readonly Action<Action> _post;
        private readonly Queue<(Action Show, Action Click)> _pending = new Queue<(Action, Action)>();
        private Action _click;
        private bool _finishing, _clicked;

        internal TrayNotifications(Action<Action> post) => _post = post;

        internal void Enqueue(Action show, Action click)
        {
            _pending.Enqueue((show, click));
            ShowNext();
        }

        private void ShowNext()
        {
            if (_finishing || _click != null || _pending.Count == 0) return;
            var next = _pending.Dequeue();
            _click = next.Click;
            next.Show();
        }

        internal void Complete(bool clicked)
        {
            if (_click == null) return;
            _clicked |= clicked;
            if (_finishing) return;
            _finishing = true;
            // Windows may deliver both close and click for a single balloon.
            _post(() =>
            {
                var action = _clicked ? _click : null;
                _click = null;
                _clicked = false;
                _finishing = false;
                try { action?.Invoke(); }
                finally { ShowNext(); }
            });
        }
    }
}
