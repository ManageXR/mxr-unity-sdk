// UNITY_5_3_OR_NEWER wraps every UnityEngine use below. Unity defines that symbol in
// every editor from 5.3 on, and the dotnet test project compiles this file without
// defining it, so Debug stays out of that build.
// It is not the SDK's minimum Unity version.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using MXR.SDK.Protocol.Guarantee;
using MXR.SDK.Protocol.Subscriptions;

#if UNITY_5_3_OR_NEWER
using UnityEngine;
#endif

namespace MXR.SDK.Transport {
    /// <summary>
    /// Binds the Admin App when running on Android, then handshakes and keeps
    /// <see cref="SocketSession"/> reading. The Messenger path is left alone.
    /// </summary>
    public sealed class SocketClient : IDisposable {
        /// <summary>
        /// Whether this client is idle, binding, reading, finished, or failed.
        /// </summary>
        public enum State {
            /// <summary>
            /// Constructed. <see cref="Connect"/> has not been called.
            /// </summary>
            Ready,

            /// <summary>
            /// Bind, file-descriptor handover, and handshake are in progress.
            /// </summary>
            Connecting,

            /// <summary>
            /// The handshake is compatible and the read loop is running.
            /// </summary>
            Connected,

            /// <summary>
            /// The socket closed after <see cref="Connected"/>, or the client was disposed while connecting or connected.
            /// </summary>
            Closed,

            /// <summary>
            /// The socket was not handed over, the hello is incompatible, or the read loop threw.
            /// <see cref="Failure"/> has the reason.
            /// </summary>
            Failed
        }

        /// <summary>
        /// Log text when <c>SOCKET_IPC</c> is off or the bind returns no fd.
        /// </summary>
        public const string SocketNotHandedOver = "the socket was not handed over";

        private readonly object _stateLock = new object();
        private readonly IProtocolClock _clock;
        private readonly Action<string> _log;
        private SocketSession _session;
        private Task _run;
        private IApplicationLifecycleEvents _lifecycle;
        private State _state = State.Ready;
        private string _failure;
        private bool _disposed;

        /// <summary>
        /// Bind and session progress. Safe to read from the player thread while the read loop runs.
        /// </summary>
        public State CurrentState {
            get {
                lock (_stateLock) {
                    return _state;
                }
            }
        }

        /// <summary>
        /// Reason for <see cref="State.Failed"/>. Null in every other state.
        /// </summary>
        public string Failure {
            get {
                lock (_stateLock) {
                    return _failure;
                }
            }
        }

        /// <summary>
        /// Raised on the thread that stored a new <see cref="CurrentState"/>.
        /// The reader thread raises <see cref="State.Connected"/>, <see cref="State.Failed"/>, and <see cref="State.Closed"/>.
        /// </summary>
        public event Action<State> StateChanged;

        /// <summary>
        /// Raised on the reader thread for each inbound <see cref="SessionEvent"/>.
        /// Snapshot and push payloads are the state-channel JSON.
        /// </summary>
        public event Action<SessionEvent> SessionEventReceived;

#if UNITY_5_3_OR_NEWER
        private SocketBootstrapper _bootstrap;
#endif

        /// <summary>
        /// Creates a client that can bind the Admin App.
        /// </summary>
        public SocketClient() : this(new UtcProtocolClock(), DefaultLog) { }

        /// <summary>
        /// Creates a client over an already connected stream. Tests use this.
        /// </summary>
        internal SocketClient(Stream stream, IProtocolClock clock, Action<string> log)
            : this(clock, log) {
            _session = CreateSession(stream, clock);
        }

        private SocketClient(IProtocolClock clock, Action<string> log) {
            if (clock == null) {
                throw new ArgumentNullException(nameof(clock));
            }

            if (log == null) {
                throw new ArgumentNullException(nameof(log));
            }

            _clock = clock;
            _log = log;
        }

        /// <summary>
        /// Binds <c>SocketBootstrapService</c>. A missing socket is logged and the Messenger path is unchanged.
        /// Uses an <see cref="ApplicationLifecycleEvents"/> instance to supply lifecycle events.
        /// </summary>
        public void Connect() {
#if UNITY_5_3_OR_NEWER
            var lifecycle = ApplicationLifecycleEvents.Create();
            if (lifecycle == null) { _log("SocketClient: not in play mode"); return; }
            Connect(lifecycle);
#endif
        }

        /// <summary>
        /// Binds <c>SocketBootstrapService</c>. A missing socket is logged and the Messenger path is unchanged.
        /// <paramref name="lifecycle"/> supplies destroy, which disposes this client, and resume, which checks the read.
        /// </summary>
        public void Connect(IApplicationLifecycleEvents lifecycle) {
            if (lifecycle == null) {
                throw new ArgumentNullException(nameof(lifecycle));
            }

            _lifecycle = lifecycle;
            lifecycle.Destroyed += Dispose;
            lifecycle.Resumed += OnResume;
#if UNITY_5_3_OR_NEWER
            SetState(State.Connecting);
            _bootstrap = new SocketBootstrapper();
            _bootstrap.Bind(OnSocketFd, OnSocketNotHandedOver);
#endif
        }

        internal void OnSocketFd(int fd) {
            lock (_stateLock) {
                if (_disposed || _session != null) {
                    CloseFd(fd);
                    return;
                }

                _session = CreateSession(new LibcSocketStream(fd), _clock);
            }

            _ = Start();
        }

        internal void OnSocketNotHandedOver(string reason) {
            _log("SocketClient: " + reason);
            SetState(State.Failed, reason);
        }

        private static void CloseFd(int fd) {
            new LibcSocketStream(fd).Close();
        }

        private static SocketSession CreateSession(Stream stream, IProtocolClock clock) {
            return new SocketSession(
                stream,
                new AckTracker(clock),
                new ReplyTracker(clock),
                new SubscriptionRegistry());
        }

        /// <summary>
        /// Runs <see cref="RunSession"/> on a background thread. <see cref="SocketSession.Handshake"/> and
        /// <see cref="SocketSession.TryReadNext"/> block in <c>libc</c> read, so they stay off the player thread.
        /// </summary>
        internal Task Start() {
            var done = new TaskCompletionSource<bool>();
            var reader = new Thread(() => {
                try {
                    RunSession();
                    done.TrySetResult(true);
                } catch (Exception ex) {
                    done.TrySetException(ex);
                }
            });
            reader.IsBackground = true;
            reader.Name = "SocketClient";
            reader.Start();
            lock (_stateLock) {
                _run = done.Task;
            }

            return done.Task;
        }

        /// <summary>
        /// Handshakes, subscribes to the three state channels, and reads until the socket closes.
        /// </summary>
        private void RunSession() {
            SetState(State.Connecting);
            var ending = _session.Run(_log, OnConnected, OnSessionEvent);
            var failed = ending as SessionRunResult.Failed;
            if (failed != null) {
                SetState(State.Failed, failed.Failure);
            } else {
                SetState(State.Closed);
            }
        }

        private void OnConnected() {
            SetState(State.Connected);
        }

        private void OnSessionEvent(SessionEvent next) {
            SessionEventReceived?.Invoke(next);
        }

        /// <summary>
        /// Sends one domain command on the connected session.
        /// Returns false when the session is not connected.
        /// </summary>
        internal bool TrySend(string type) {
            return TrySend(type, null);
        }

        /// <summary>
        /// Sends one domain command on the connected session.
        /// <paramref name="payload"/> is the JSON body, or null when the command has none.
        /// Returns false when the session is not connected.
        /// </summary>
        internal bool TrySend(string type, byte[] payload) {
            return TrySend(type, payload, null);
        }

        /// <summary>
        /// Sends one domain command on the connected session.
        /// <paramref name="onId"/> runs after the id is chosen and before the frame is written.
        /// Returns false when the session is not connected. <paramref name="onId"/> is not called in that case.
        /// </summary>
        internal bool TrySend(string type, byte[] payload, Action<long> onId) {
            SocketSession session;
            lock (_stateLock) {
                if (_disposed || _state != State.Connected) {
                    return false;
                }

                session = _session;
            }

            if (session == null) {
                return false;
            }

            session.Send(type, payload, onId);
            return true;
        }

        private void OnResume() {
            Task run;
            lock (_stateLock) {
                if (_disposed) {
                    return;
                }

                run = _run;
            }

            if (run == null || !run.IsCompleted) {
                return;
            }

            if (run.IsFaulted) {
                var error = run.Exception == null
                    ? "reader failed"
                    : run.Exception.GetBaseException().Message;
                SetState(State.Failed, error);
                return;
            }

            SetState(State.Closed);
        }

        private void SetState(State next, string failure = null) {
            State before;
            State after;
            lock (_stateLock) {
                before = _state;
                if (TryStateChange(next) && next == State.Failed) {
                    _failure = failure;
                }

                after = _state;
            }

            if (before != after) {
                StateChanged?.Invoke(after);
            }
        }

        /// <summary>
        /// Stores <paramref name="next"/> when <see cref="IsTerminal"/> allows it.
        /// Returns true when the state was stored. Callers already hold <c>_stateLock</c>.
        /// </summary>
        private bool TryStateChange(State next) {
            if (IsTerminal(next)) {
                return false;
            }
            _state = next;
            return true;
        }

        /// <summary>
        /// Returns true when <paramref name="next"/> must not be stored.
        /// <see cref="State.Failed"/> and <see cref="State.Closed"/> stay as they are.
        /// A dispose while connecting or connected records <see cref="State.Closed"/>.
        /// </summary>
        private bool IsTerminal(State next) {
            if (_state == State.Failed || _state == State.Closed) {
                return true;
            }

            if (_disposed && (_state == State.Connecting || _state == State.Connected)) {
                _state = State.Closed;
                return true;
            }

            if (next == State.Closed && _state != State.Connecting && _state != State.Connected) {
                return true;
            }

            return false;
        }

        /// <summary>
        /// Closes the socket, which unblocks the read, and waits for that read to finish.
        /// Also runs when the player object is destroyed.
        /// </summary>
        public void Dispose() {
            SocketSession session;
            Task run;
            lock (_stateLock) {
                if (_disposed) {
                    return;
                }

                _disposed = true;
                session = _session;
                run = _run;
            }

            if (_lifecycle != null) {
                _lifecycle.Destroyed -= Dispose;
                _lifecycle.Resumed -= OnResume;
                _lifecycle = null;
            }

            if (session != null) {
                session.Dispose();
            }

            if (run == null) {
                lock (_stateLock) {
                    run = _run;
                }
            }

            if (run != null && !run.IsCompleted) {
                try {
                    run.Wait(TimeSpan.FromSeconds(1));
                } catch (AggregateException) {
                }
            }

            SetState(State.Closed);
#if UNITY_5_3_OR_NEWER
            _bootstrap = null;
#endif
        }

        private static void DefaultLog(string message) {
#if UNITY_5_3_OR_NEWER
            Debug.Log(message);
#endif
        }
    }
}
