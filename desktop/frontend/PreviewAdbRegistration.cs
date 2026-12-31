using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ArtemisOS.Frontend
{
    internal sealed class PreviewAdbRegistration : IDisposable
    {
        private const int RetryMilliseconds = 4000;
        private const int RequestTimeout = 1500;
        private readonly object gate = new object();
        private readonly Timer timer;
        private readonly int serverPort;
        private readonly string serial;
        private readonly string target;
        private readonly string localhostTarget;
        private bool disposed;

        internal PreviewAdbRegistration(int consolePort, int serverPort = 5037)
        {
            this.serverPort = serverPort;
            serial = "emulator-" + consolePort.ToString(CultureInfo.InvariantCulture);
            string adbPort = (consolePort + 1).ToString(CultureInfo.InvariantCulture);
            target = "127.0.0.1:" + adbPort;
            localhostTarget = "localhost:" + adbPort;
            timer = new Timer(Refresh, null, Timeout.Infinite, Timeout.Infinite);
            timer.Change(0, Timeout.Infinite);
        }

        private void Refresh(object state)
        {
            lock (gate)
            {
                if (disposed) return;
                try
                {
                    string devices = Query("host:devices");
                    if (!IsListed(devices)) Query("host:connect:" + target);
                }
                catch (SocketException) { } // The shared server may start after ArtemisOS.
                catch (IOException) { } // It may also be restarting or temporarily busy.
                timer.Change(RetryMilliseconds, Timeout.Infinite);
            }
        }

        private bool IsListed(string devices)
        {
            foreach (string line in devices.Split('\n'))
            {
                string[] fields = line.TrimEnd('\r').Split('\t');
                if (fields.Length == 2 && (fields[1] == "device" || fields[1] == "unauthorized") &&
                    (fields[0] == serial || fields[0] == target || fields[0] == localhostTarget)) return true;
            }
            return false;
        }

        private string Query(string request)
        {
            // A direct query leaves the shared ADB server under its owner's control.
            // The bundled adb client can otherwise replace a server of another version.
            var elapsed = Stopwatch.StartNew();
            using (var client = new TcpClient(AddressFamily.InterNetwork))
            {
                IAsyncResult connect = client.BeginConnect(IPAddress.Loopback, serverPort, null, null);
                using (WaitHandle ready = connect.AsyncWaitHandle)
                    if (!ready.WaitOne(RequestTimeout)) throw new IOException("Shared ADB connection timed out.");
                client.EndConnect(connect);
                using (NetworkStream stream = client.GetStream())
                {
                    stream.WriteTimeout = RequestTimeout;
                    byte[] frame = Encoding.ASCII.GetBytes(request.Length.ToString("X4", CultureInfo.InvariantCulture) + request);
                    stream.Write(frame, 0, frame.Length);
                    if (Read(stream, 4, elapsed) != "OKAY") throw new IOException("Shared ADB rejected the request.");
                    int size;
                    if (!Int32.TryParse(Read(stream, 4, elapsed), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out size))
                        throw new IOException("Shared ADB returned an invalid response length.");
                    return Read(stream, size, elapsed);
                }
            }
        }

        private static string Read(NetworkStream stream, int size, Stopwatch elapsed)
        {
            var buffer = new byte[size];
            int offset = 0;
            while (offset < size)
            {
                int remaining = RequestTimeout - (int)elapsed.ElapsedMilliseconds;
                if (remaining <= 0) throw new IOException("Shared ADB response timed out.");
                stream.ReadTimeout = remaining;
                int count = stream.Read(buffer, offset, size - offset);
                if (count == 0) throw new EndOfStreamException();
                offset += count;
            }
            return Encoding.UTF8.GetString(buffer);
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                timer.Dispose();
            }
        }

        // Only while the owning engine is still alive. Never disconnect a whole
        // server, or a replacement VM which may later reuse this port.
        internal void DisconnectTarget()
        {
            Dispose();
            try { Query("host:disconnect:" + target); }
            catch (SocketException) { }
            catch (IOException) { }
        }
    }
}
