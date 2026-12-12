using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DangjinTextbookLauncher
{
    internal static class NativeMethods
    {
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SetProcessDPIAware();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern bool SetDllDirectory(string lpPathName);
    }

    internal static class Program
    {
        private const string WebView2Version = "1.0.4370.26";
        private const string DefaultAppTitle = "우리 고장 당진 e교과서";

        private static string GetWindowTitle()
        {
            try
            {
                string name = Path.GetFileNameWithoutExtension(Application.ExecutablePath);
                if (!string.IsNullOrEmpty(name))
                {
                    return name;
                }
            }
            catch
            {
            }
            return DefaultAppTitle;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            EnableHighDpi();

            int servePort;
            bool serveOnly = TryParseServeOnly(args, out servePort);
            string appTitle = DefaultAppTitle;

            EmbeddedHttpServer server = null;
            try
            {
                server = new EmbeddedHttpServer(serveOnly ? servePort : 0);
                server.Start();

                if (serveOnly)
                {
                    ManualResetEventSlim stopEvent = new ManualResetEventSlim(false);
                    Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
                    {
                        e.Cancel = true;
                        stopEvent.Set();
                    };
                    AppDomain.CurrentDomain.ProcessExit += delegate(object sender, EventArgs e)
                    {
                        stopEvent.Set();
                    };
                    stopEvent.Wait();
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                appTitle = GetWindowTitle();

                string wv2Dir = PrepareWebView2Assemblies();
                Exception webViewError = null;
                try
                {
                    WebViewHostRunner.Run(server.BaseUrl, appTitle, wv2Dir);
                }
                catch (Exception ex)
                {
                    webViewError = ex;
                }

                if (webViewError != null)
                {
                    RunFallbackBrowser(server.BaseUrl, appTitle, webViewError);
                }

                return 0;
            }
            catch (Exception ex)
            {
                if (!serveOnly)
                {
                    MessageBox.Show(
                        "e교과서를 시작하는 중 오류가 발생했습니다.\n\n" + ex.Message,
                        appTitle,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error
                    );
                }
                return 1;
            }
            finally
            {
                if (server != null)
                {
                    server.Dispose();
                }
            }
        }

        private static void EnableHighDpi()
        {
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
                if (NativeMethods.SetProcessDpiAwarenessContext(new IntPtr(-4)))
                {
                    return;
                }
            }
            catch
            {
            }
            try
            {
                NativeMethods.SetProcessDPIAware();
            }
            catch
            {
            }
        }

        private static bool TryParseServeOnly(string[] args, out int port)
        {
            port = 18923;
            if (args == null) return false;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--serve-only", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length)
                    {
                        int parsed;
                        if (int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) &&
                            parsed > 0 && parsed <= 65535)
                        {
                            port = parsed;
                        }
                    }
                    return true;
                }
            }
            return false;
        }

        private static string PrepareWebView2Assemblies()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string wv2Dir = Path.Combine(localAppData, "DangjinTextbook", "wv2", WebView2Version);
            Directory.CreateDirectory(wv2Dir);

            ExtractResourceFile("wv2_core.dll", Path.Combine(wv2Dir, "Microsoft.Web.WebView2.Core.dll"));
            ExtractResourceFile("wv2_winforms.dll", Path.Combine(wv2Dir, "Microsoft.Web.WebView2.WinForms.dll"));
            string loaderRes = Environment.Is64BitProcess ? "wv2_loader_x64.dll" : "wv2_loader_x86.dll";
            ExtractResourceFile(loaderRes, Path.Combine(wv2Dir, "WebView2Loader.dll"));

            NativeMethods.SetDllDirectory(wv2Dir);

            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs resolveArgs)
            {
                AssemblyName requested = new AssemblyName(resolveArgs.Name);
                string candidate = Path.Combine(wv2Dir, requested.Name + ".dll");
                if (File.Exists(candidate))
                {
                    return Assembly.LoadFrom(candidate);
                }
                return null;
            };

            return wv2Dir;
        }

        private static void ExtractResourceFile(string resourceName, string targetPath)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream stream = asm.GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                {
                    throw new FileNotFoundException("Embedded resource missing: " + resourceName);
                }

                if (File.Exists(targetPath))
                {
                    FileInfo fi = new FileInfo(targetPath);
                    if (fi.Length == stream.Length)
                    {
                        return;
                    }
                }

                try
                {
                    using (FileStream fs = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.Read))
                    {
                        stream.CopyTo(fs);
                    }
                }
                catch (IOException)
                {
                    // Already locked by another running instance with same version
                }
            }
        }

        private static void RunFallbackBrowser(string baseUrl, string appTitle, Exception cause)
        {
            LaunchBrowserUrl(baseUrl);

            Form controlForm = new Form();
            controlForm.Text = appTitle;
            controlForm.ClientSize = new Size(420, 170);
            controlForm.FormBorderStyle = FormBorderStyle.FixedDialog;
            controlForm.MaximizeBox = false;
            controlForm.StartPosition = FormStartPosition.CenterScreen;
            try
            {
                controlForm.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }

            Label infoLabel = new Label();
            infoLabel.AutoSize = false;
            infoLabel.Bounds = new Rectangle(20, 18, 380, 72);
            infoLabel.Text =
                "우리 고장 당진 e교과서가 브라우저에서 실행 중입니다.\n" +
                "이 창을 닫으면 로컬 교과서 서버가 종료됩니다.\n\n" +
                "(참고: WebView2 실행 불가로 기본 브라우저 모드로 열렸습니다.)";

            Button reopenBtn = new Button();
            reopenBtn.Text = "교과서 다시 열기";
            reopenBtn.Bounds = new Rectangle(90, 108, 130, 36);
            reopenBtn.Click += delegate(object sender, EventArgs e)
            {
                LaunchBrowserUrl(baseUrl);
            };

            Button closeBtn = new Button();
            closeBtn.Text = "종료";
            closeBtn.Bounds = new Rectangle(236, 108, 94, 36);
            closeBtn.Click += delegate(object sender, EventArgs e)
            {
                controlForm.Close();
            };

            controlForm.Controls.Add(infoLabel);
            controlForm.Controls.Add(reopenBtn);
            controlForm.Controls.Add(closeBtn);
            Application.Run(controlForm);
        }

        private static void LaunchBrowserUrl(string url)
        {
            string[] edgeCandidates = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe")
            };

            for (int i = 0; i < edgeCandidates.Length; i++)
            {
                if (File.Exists(edgeCandidates[i]))
                {
                    Process.Start(new ProcessStartInfo(edgeCandidates[i], "--app=\"" + url + "\"") { UseShellExecute = false });
                    return;
                }
            }

            string[] chromeCandidates = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
            };

            for (int i = 0; i < chromeCandidates.Length; i++)
            {
                if (File.Exists(chromeCandidates[i]))
                {
                    Process.Start(new ProcessStartInfo(chromeCandidates[i], "--app=\"" + url + "\"") { UseShellExecute = false });
                    return;
                }
            }

            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }

    internal static class WebViewHostRunner
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Run(string baseUrl, string title, string wv2Dir)
        {
            Form form = new Form();
            form.Text = title;
            form.WindowState = FormWindowState.Maximized;
            form.MinimumSize = new Size(960, 640);
            try
            {
                form.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }

            WebView2 webView = new WebView2();
            webView.Dock = DockStyle.Fill;
            form.Controls.Add(webView);

            FormWindowState savedWindowState = FormWindowState.Maximized;
            FormBorderStyle savedBorderStyle = FormBorderStyle.Sizable;
            Exception initException = null;

            form.Load += async delegate(object sender, EventArgs e)
            {
                try
                {
                    string userDataFolder = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "DangjinTextbook",
                        "WebView2"
                    );
                    Directory.CreateDirectory(userDataFolder);

                    CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
                    await webView.EnsureCoreWebView2Async(env);

                    CoreWebView2 core = webView.CoreWebView2;
                    core.Settings.IsStatusBarEnabled = false;
                    core.Settings.AreDevToolsEnabled = false;
                    core.Settings.AreDefaultContextMenusEnabled = true;

                    core.NewWindowRequested += delegate(object s2, CoreWebView2NewWindowRequestedEventArgs e2)
                    {
                        e2.Handled = true;
                        string uri = e2.Uri ?? "";
                        if ((uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                             uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
                            !uri.StartsWith(baseUrl, StringComparison.OrdinalIgnoreCase))
                        {
                            try
                            {
                                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                            }
                            catch
                            {
                            }
                        }
                    };

                    core.ContainsFullScreenElementChanged += delegate(object s2, object e2)
                    {
                        if (core.ContainsFullScreenElement)
                        {
                            savedBorderStyle = form.FormBorderStyle;
                            savedWindowState = form.WindowState;
                            form.FormBorderStyle = FormBorderStyle.None;
                            form.WindowState = FormWindowState.Maximized;
                        }
                        else
                        {
                            form.FormBorderStyle = savedBorderStyle;
                            form.WindowState = savedWindowState;
                        }
                    };

                    core.Navigate(baseUrl);
                }
                catch (Exception ex)
                {
                    initException = ex;
                    try
                    {
                        form.Close();
                    }
                    catch
                    {
                    }
                }
            };

            Application.Run(form);

            if (initException != null)
            {
                throw initException;
            }
        }
    }

    internal sealed class EmbeddedHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly MemoryStream _zipStream;
        private readonly ZipArchive _archive;
        private readonly Dictionary<string, ZipArchiveEntry> _entries;
        private readonly ConcurrentDictionary<string, byte[]> _cache;
        private readonly object _zipLock = new object();
        private volatile bool _running;
        private Thread _acceptThread;

        internal string BaseUrl { get; private set; }

        internal EmbeddedHttpServer(int port)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            _zipStream = TryReadOverlayZip(asm.Location);
            if (_zipStream == null)
            {
                Stream res = asm.GetManifestResourceStream("webroot.zip");
                if (res == null)
                {
                    throw new FileNotFoundException("Embedded or overlay 'webroot.zip' package not found.");
                }
                _zipStream = new MemoryStream();
                res.CopyTo(_zipStream);
                res.Dispose();
                _zipStream.Position = 0;
            }

            _archive = new ZipArchive(_zipStream, ZipArchiveMode.Read, true);
            _entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (ZipArchiveEntry entry in _archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }
                string normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
                _entries[normalized] = entry;
            }

            _cache = new ConcurrentDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            _listener = new TcpListener(IPAddress.Loopback, port);
        }

        private static MemoryStream TryReadOverlayZip(string exePath)
        {
            try
            {
                if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                {
                    return null;
                }
                using (FileStream fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Length < 24)
                    {
                        return null;
                    }
                    fs.Seek(-24, SeekOrigin.End);
                    byte[] footer = new byte[24];
                    int footerRead = fs.Read(footer, 0, 24);
                    if (footerRead != 24)
                    {
                        return null;
                    }
                    string magic = Encoding.ASCII.GetString(footer, 16, 8);
                    if (magic != "DJTBEXE1")
                    {
                        return null;
                    }

                    ulong zipOffset = BitConverter.ToUInt64(footer, 0);
                    ulong zipLength = BitConverter.ToUInt64(footer, 8);
                    ulong dataLimit = (ulong)(fs.Length - 24);
                    if (zipOffset == 0 || zipLength == 0 || zipOffset > dataLimit || zipLength > (dataLimit - zipOffset) || zipLength > (ulong)int.MaxValue)
                    {
                        return null;
                    }

                    fs.Seek((long)zipOffset, SeekOrigin.Begin);
                    int remaining = (int)zipLength;
                    MemoryStream ms = new MemoryStream(remaining);
                    byte[] buffer = new byte[65536];
                    while (remaining > 0)
                    {
                        int toRead = remaining < buffer.Length ? remaining : buffer.Length;
                        int n = fs.Read(buffer, 0, toRead);
                        if (n <= 0)
                        {
                            ms.Dispose();
                            return null;
                        }
                        ms.Write(buffer, 0, n);
                        remaining -= n;
                    }
                    ms.Position = 0;
                    return ms;
                }
            }
            catch
            {
                return null;
            }
        }

        internal void Start()
        {
            _listener.Start();
            int actualPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = "http://127.0.0.1:" + actualPort.ToString(CultureInfo.InvariantCulture) + "/";
            _running = true;
            _acceptThread = new Thread(AcceptLoop);
            _acceptThread.IsBackground = true;
            _acceptThread.Start();
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(HandleClient, client);
                }
                catch (SocketException)
                {
                    if (!_running) break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                }
            }
        }

        private void HandleClient(object state)
        {
            TcpClient client = (TcpClient)state;
            try
            {
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 30000;
                using (NetworkStream stream = client.GetStream())
                {
                    string requestLine;
                    Dictionary<string, string> headers;
                    if (!ReadHttpRequest(stream, out requestLine, out headers))
                    {
                        return;
                    }

                    string[] parts = requestLine.Split(' ');
                    if (parts.Length < 2)
                    {
                        WriteSimpleResponse(stream, "400 Bad Request", "Bad Request", false);
                        return;
                    }

                    string method = parts[0].ToUpperInvariant();
                    if (method != "GET" && method != "HEAD")
                    {
                        WriteSimpleResponse(stream, "405 Method Not Allowed", "Method Not Allowed", method == "HEAD");
                        return;
                    }

                    bool isHead = (method == "HEAD");
                    string rawTarget = parts[1];
                    int qIdx = rawTarget.IndexOf('?');
                    if (qIdx >= 0) rawTarget = rawTarget.Substring(0, qIdx);
                    int hIdx = rawTarget.IndexOf('#');
                    if (hIdx >= 0) rawTarget = rawTarget.Substring(0, hIdx);

                    string relPath = Uri.UnescapeDataString(rawTarget).TrimStart('/');
                    if (string.IsNullOrEmpty(relPath))
                    {
                        relPath = "index.html";
                    }

                    if (relPath.Contains("..") || relPath.Contains("\\"))
                    {
                        WriteSimpleResponse(stream, "403 Forbidden", "Forbidden", isHead);
                        return;
                    }

                    byte[] data = GetAssetBytes(relPath);
                    if (data == null)
                    {
                        WriteSimpleResponse(stream, "404 Not Found", "Not Found", isHead);
                        return;
                    }

                    string contentType = GetMimeType(relPath);
                    string rangeHeader;
                    if (headers.TryGetValue("range", out rangeHeader) && !string.IsNullOrEmpty(rangeHeader))
                    {
                        long start;
                        long end;
                        if (TryParseRange(rangeHeader, data.LongLength, out start, out end))
                        {
                            long length = end - start + 1;
                            StringBuilder sb = new StringBuilder();
                            sb.Append("HTTP/1.1 206 Partial Content\r\n");
                            sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
                            sb.Append("Accept-Ranges: bytes\r\n");
                            sb.Append("Content-Range: bytes ")
                              .Append(start.ToString(CultureInfo.InvariantCulture))
                              .Append("-")
                              .Append(end.ToString(CultureInfo.InvariantCulture))
                              .Append("/")
                              .Append(data.LongLength.ToString(CultureInfo.InvariantCulture))
                              .Append("\r\n");
                            sb.Append("Content-Length: ").Append(length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                            sb.Append("Cache-Control: no-store\r\n");
                            sb.Append("Connection: close\r\n\r\n");

                            byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
                            stream.Write(headerBytes, 0, headerBytes.Length);
                            if (!isHead && length > 0)
                            {
                                stream.Write(data, (int)start, (int)length);
                            }
                            stream.Flush();
                            return;
                        }
                        else
                        {
                            StringBuilder sb416 = new StringBuilder();
                            sb416.Append("HTTP/1.1 416 Range Not Satisfiable\r\n");
                            sb416.Append("Content-Range: bytes */")
                                 .Append(data.LongLength.ToString(CultureInfo.InvariantCulture))
                                 .Append("\r\n");
                            sb416.Append("Content-Length: 0\r\n");
                            sb416.Append("Connection: close\r\n\r\n");
                            byte[] h416 = Encoding.ASCII.GetBytes(sb416.ToString());
                            stream.Write(h416, 0, h416.Length);
                            stream.Flush();
                            return;
                        }
                    }

                    StringBuilder ok = new StringBuilder();
                    ok.Append("HTTP/1.1 200 OK\r\n");
                    ok.Append("Content-Type: ").Append(contentType).Append("\r\n");
                    ok.Append("Accept-Ranges: bytes\r\n");
                    ok.Append("Content-Length: ").Append(data.LongLength.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                    ok.Append("Cache-Control: no-store\r\n");
                    ok.Append("Connection: close\r\n\r\n");
                    byte[] okHeader = Encoding.ASCII.GetBytes(ok.ToString());
                    stream.Write(okHeader, 0, okHeader.Length);
                    if (!isHead && data.Length > 0)
                    {
                        stream.Write(data, 0, data.Length);
                    }
                    stream.Flush();
                }
            }
            catch
            {
            }
            finally
            {
                try
                {
                    client.Close();
                }
                catch
                {
                }
            }
        }

        private byte[] GetAssetBytes(string relPath)
        {
            byte[] cached;
            if (_cache.TryGetValue(relPath, out cached))
            {
                return cached;
            }

            ZipArchiveEntry entry;
            if (!_entries.TryGetValue(relPath, out entry))
            {
                return null;
            }

            byte[] bytes;
            lock (_zipLock)
            {
                if (_cache.TryGetValue(relPath, out cached))
                {
                    return cached;
                }
                using (Stream entryStream = entry.Open())
                using (MemoryStream ms = new MemoryStream())
                {
                    entryStream.CopyTo(ms);
                    bytes = ms.ToArray();
                }
                _cache[relPath] = bytes;
            }
            return bytes;
        }

        private static bool ReadHttpRequest(Stream stream, out string requestLine, out Dictionary<string, string> headers)
        {
            requestLine = null;
            headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            List<byte> buffer = new List<byte>(1024);
            byte[] one = new byte[1];
            int matchState = 0;
            while (buffer.Count < 32768)
            {
                int read = stream.Read(one, 0, 1);
                if (read <= 0)
                {
                    return false;
                }
                byte b = one[0];
                buffer.Add(b);
                if (matchState == 0 && b == '\r') matchState = 1;
                else if (matchState == 1 && b == '\n') matchState = 2;
                else if (matchState == 2 && b == '\r') matchState = 3;
                else if (matchState == 3 && b == '\n') break;
                else matchState = (b == '\r') ? 1 : 0;
            }

            string raw = Encoding.ASCII.GetString(buffer.ToArray());
            string[] lines = raw.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0)
            {
                return false;
            }

            requestLine = lines[0];
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                {
                    string key = lines[i].Substring(0, colon).Trim();
                    string val = lines[i].Substring(colon + 1).Trim();
                    headers[key] = val;
                }
            }
            return true;
        }

        private static bool TryParseRange(string header, long totalLength, out long start, out long end)
        {
            start = 0;
            end = totalLength - 1;
            if (totalLength <= 0) return false;
            string trimmed = header.Trim();
            if (!trimmed.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
            string spec = trimmed.Substring(6).Trim();
            int comma = spec.IndexOf(',');
            if (comma >= 0) spec = spec.Substring(0, comma).Trim();
            int dash = spec.IndexOf('-');
            if (dash < 0) return false;

            string left = spec.Substring(0, dash).Trim();
            string right = spec.Substring(dash + 1).Trim();

            if (string.IsNullOrEmpty(left))
            {
                long suffix;
                if (!long.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out suffix) || suffix <= 0)
                {
                    return false;
                }
                start = Math.Max(0L, totalLength - suffix);
                end = totalLength - 1;
                return true;
            }

            if (!long.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out start) ||
                start < 0 || start >= totalLength)
            {
                return false;
            }

            if (string.IsNullOrEmpty(right))
            {
                end = totalLength - 1;
                return true;
            }

            if (!long.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out end) || end < start)
            {
                return false;
            }
            if (end >= totalLength)
            {
                end = totalLength - 1;
            }
            return true;
        }

        private static void WriteSimpleResponse(Stream stream, string status, string body, bool isHead)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            string head =
                "HTTP/1.1 " + status + "\r\n" +
                "Content-Type: text/plain; charset=utf-8\r\n" +
                "Content-Length: " + bodyBytes.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" +
                "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(head);
            stream.Write(headerBytes, 0, headerBytes.Length);
            if (!isHead && bodyBytes.Length > 0)
            {
                stream.Write(bodyBytes, 0, bodyBytes.Length);
            }
            stream.Flush();
        }

        private static string GetMimeType(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".html" || ext == ".htm") return "text/html; charset=utf-8";
            if (ext == ".js" || ext == ".mjs") return "application/javascript; charset=utf-8";
            if (ext == ".css") return "text/css; charset=utf-8";
            if (ext == ".json") return "application/json; charset=utf-8";
            if (ext == ".svg") return "image/svg+xml";
            if (ext == ".pdf") return "application/pdf";
            if (ext == ".png") return "image/png";
            if (ext == ".jpg" || ext == ".jpeg") return "image/jpeg";
            if (ext == ".ico") return "image/x-icon";
            if (ext == ".woff2") return "font/woff2";
            if (ext == ".woff") return "font/woff";
            return "application/octet-stream";
        }

        public void Dispose()
        {
            _running = false;
            try
            {
                _listener.Stop();
            }
            catch
            {
            }
            try
            {
                _archive.Dispose();
            }
            catch
            {
            }
            try
            {
                _zipStream.Dispose();
            }
            catch
            {
            }
        }
    }
}
