using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Nemcache.Service
{
    internal class RequestResponseTcpServer : IDisposable
    {
        private readonly CancellationTokenSource _cancellationTokenSource = new CancellationTokenSource();
        private readonly RequestDispatcher _dispatcher;
        private readonly TcpListener _listener;

        public RequestResponseTcpServer(IPAddress address, int port, RequestDispatcher dispatcher)
        {
            _dispatcher = dispatcher;
            Address = address;
            Port = port;
            _listener = new TcpListener(address, port);
        }

        public IPAddress Address { get; set; }
        public int Port { get; set; }

        public void Start()
        {
            _listener.Start();
            _ = Task.Run(ListenForClientsAsync);
        }

        // Never async void: an exception escaping an async void method (e.g. a cancellation racing
        // with Stop) is rethrown on the thread pool and terminates the process.
        private async Task ListenForClientsAsync()
        {
            var token = _cancellationTokenSource.Token;
            while (!token.IsCancellationRequested)
            {
                TcpClient tcpClient;
                try
                {
                    tcpClient = await _listener.AcceptTcpClientAsync(token);
                }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
                {
                    break;
                }

                tcpClient.NoDelay = true;
                _ = Task.Run(() => HandleClientAsync(tcpClient));
            }
        }

        private async Task HandleClientAsync(TcpClient tcpClient)
        {
            bool disconnected = false;
            try
            {
                using (tcpClient)
                using (var stream = tcpClient.GetStream())
                {
                    while (!disconnected)
                    {
                        await _dispatcher.Dispatch(stream, stream, "", () =>
                            {
                                disconnected = true;
                                tcpClient.Close();
                            });
                    }
                }
            }
            catch (Exception e) when (e is ObjectDisposedException or OperationCanceledException)
            {
                // ignore disposal during shutdown
            }
            catch (IOException exception)
            {
                Console.WriteLine("[ERROR] {0}", exception.Message);
            }
        }

        private int _disposed;

        public void Stop()
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;
            _listener.Stop();
            _cancellationTokenSource.Cancel();
        }

        // Safe to call more than once: Service.Dispose and the DI container both dispose this singleton.
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _listener.Stop();
            _cancellationTokenSource.Cancel();
            _cancellationTokenSource.Dispose();
        }
    }
}