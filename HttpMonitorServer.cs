using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace HttpMonitor
{
    // ─────────────────────────────────────────────
    //  DATA MODELS
    // ─────────────────────────────────────────────

    public class MessageItem
    {
        public string Id { get; set; } = string.Empty;
        public string Timestamp { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
    }

    public class LogEntry
    {
        public DateTime Time { get; set; }
        public string Method { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string Headers { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public int StatusCode { get; set; }
        public double ProcessingMs { get; set; }
    }

    // ─────────────────────────────────────────────
    //  HTTP SERVER
    // ─────────────────────────────────────────────

    public class HttpMonitorServer
    {
        private HttpListener? _listener;
        private CancellationTokenSource? _cts;
        private readonly object _lock = new();

        // Stats
        public int TotalRequests { get; private set; }
        public int GetRequests { get; private set; }
        public int PostRequests { get; private set; }
        private readonly List<double> _processingTimes = new();
        public double AverageProcessingMs => _processingTimes.Count == 0 ? 0
            : _processingTimes.Sum() / _processingTimes.Count;

        // Messages stored by POST
        public ObservableCollection<MessageItem> Messages { get; } = new();
        private int _msgCounter = 0;

        // All log entries (for filtering)
        public List<LogEntry> LogEntries { get; } = new();

        // Chart data: requests per minute
        public Dictionary<string, int> RequestsPerMinute { get; } = new();
        public Dictionary<string, int> GetPerMinute { get; } = new();
        public Dictionary<string, int> PostPerMinute { get; } = new();
        public Dictionary<int, int> RequestsPerHour { get; } = new();
        public Dictionary<int, int> GetPerHour { get; } = new();
        public Dictionary<int, int> PostPerHour { get; } = new();

        // Events
        public event Action<LogEntry>? OnRequestLogged;
        public event Action? OnStatsUpdated;

        public bool IsRunning { get; private set; }

        public async Task StartAsync(int port)
        {
            if (IsRunning) return;

            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://localhost:{port}/");

            try
            {
                _listener.Start();
            }
            catch (HttpListenerException ex)
            {
                throw new Exception($"Не удалось запустить сервер на порту {port}. Возможно, порт занят другим приложением. Попробуйте другой порт (например 8081, 8082).\n\nДетали: {ex.Message}");
            }

            IsRunning = true;
            _cts = new CancellationTokenSource();

            // Accept requests in background
            _ = Task.Run(() => AcceptLoop(_cts.Token));
            await Task.CompletedTask;
        }

        public void Stop()
        {
            _cts?.Cancel();
            try { _listener?.Stop(); } catch { }
            IsRunning = false;
        }

        private async Task AcceptLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var context = await _listener!.GetContextAsync();
                    // Handle each request on a thread-pool thread
                    _ = Task.Run(() => HandleRequest(context), ct);
                }
                catch (HttpListenerException) { break; }
                catch (ObjectDisposedException) { break; }
                catch { }
            }
        }

        private async Task HandleRequest(HttpListenerContext ctx)
        {
            var sw = Stopwatch.StartNew();
            var req = ctx.Request;
            var res = ctx.Response;

            string body = string.Empty;
            string responseBody = string.Empty;
            int statusCode = 200;

            try
            {
                // Read body
                if (req.HasEntityBody)
                {
                    using var sr = new StreamReader(req.InputStream, req.ContentEncoding);
                    body = await sr.ReadToEndAsync();
                }

                // Read headers
                var headerSb = new StringBuilder();
                foreach (string? key in req.Headers.Keys)
                    headerSb.AppendLine($"  {key}: {req.Headers[key]}");

                // Route
                switch (req.HttpMethod.ToUpper())
                {
                    case "GET":
                        (statusCode, responseBody) = HandleGet();
                        break;
                    case "POST":
                        (statusCode, responseBody) = HandlePost(body, req.RemoteEndPoint?.ToString() ?? "unknown");
                        break;
                    default:
                        statusCode = 405;
                        responseBody = JsonConvert.SerializeObject(new
                        {
                            error = "Method Not Allowed",
                            allowed = new[] { "GET", "POST" }
                        });
                        break;
                }

                sw.Stop();

                // Write response
                res.StatusCode = statusCode;
                res.ContentType = "application/json; charset=utf-8";
                byte[] buffer = Encoding.UTF8.GetBytes(responseBody);
                res.ContentLength64 = buffer.Length;
                await res.OutputStream.WriteAsync(buffer);
                res.Close();

                // Record stats
                var entry = new LogEntry
                {
                    Time = DateTime.Now,
                    Method = req.HttpMethod.ToUpper(),
                    Url = req.Url?.ToString() ?? "",
                    Headers = headerSb.ToString(),
                    Body = body,
                    StatusCode = statusCode,
                    ProcessingMs = sw.Elapsed.TotalMilliseconds
                };

                lock (_lock)
                {
                    TotalRequests++;
                    if (req.HttpMethod.ToUpper() == "GET") GetRequests++;
                    else if (req.HttpMethod.ToUpper() == "POST") PostRequests++;
                    _processingTimes.Add(entry.ProcessingMs);
                    LogEntries.Add(entry);
                    RecordTimeStats(entry.Method);
                }

                OnRequestLogged?.Invoke(entry);
                OnStatsUpdated?.Invoke();
            }
            catch (Exception ex)
            {
                try
                {
                    res.StatusCode = 500;
                    byte[] errBytes = Encoding.UTF8.GetBytes(
                        JsonConvert.SerializeObject(new { error = ex.Message }));
                    res.ContentLength64 = errBytes.Length;
                    await res.OutputStream.WriteAsync(errBytes);
                    res.Close();
                }
                catch { }
            }
        }

        private (int, string) HandleGet()
        {
            var payload = new
            {
                status = "running",
                totalRequests = TotalRequests,
                getRequests = GetRequests,
                postRequests = PostRequests,
                messagesStored = Messages.Count,
                avgProcessingMs = Math.Round(AverageProcessingMs, 2),
                serverTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            };
            return (200, JsonConvert.SerializeObject(payload, Formatting.Indented));
        }

        private (int, string) HandlePost(string body, string source)
        {
            // Empty body
            if (string.IsNullOrWhiteSpace(body))
            {
                return (400, JsonConvert.SerializeObject(new
                {
                    error = "Bad Request",
                    detail = "Request body is empty. Expected JSON: {\"message\": \"...\"}"
                }));
            }

            // Try parse JSON
            Dictionary<string, string>? data;
            try
            {
                data = JsonConvert.DeserializeObject<Dictionary<string, string>>(body);
            }
            catch (JsonException ex)
            {
                return (400, JsonConvert.SerializeObject(new
                {
                    error = "Bad Request",
                    detail = $"Invalid JSON: {ex.Message}"
                }));
            }

            if (data == null || !data.ContainsKey("message"))
            {
                return (400, JsonConvert.SerializeObject(new
                {
                    error = "Bad Request",
                    detail = "JSON must contain field 'message'. Example: {\"message\": \"Hello\"}"
                }));
            }

            string messageText = data["message"];

            if (string.IsNullOrWhiteSpace(messageText))
            {
                return (400, JsonConvert.SerializeObject(new
                {
                    error = "Bad Request",
                    detail = "Field 'message' must not be empty."
                }));
            }

            // Save message
            int id = Interlocked.Increment(ref _msgCounter);
            var item = new MessageItem
            {
                Id = $"msg-{id:D4}",
                Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Message = messageText,
                Source = source
            };

            // Must be on UI thread for ObservableCollection
            App.Current.Dispatcher.Invoke(() => Messages.Add(item));

            return (201, JsonConvert.SerializeObject(new
            {
                success = true,
                id = item.Id,
                message = messageText,
                timestamp = item.Timestamp
            }));
        }

        private void RecordTimeStats(string method)
        {
            string minuteKey = DateTime.Now.ToString("HH:mm");
            int hourKey = DateTime.Now.Hour;

            if (!RequestsPerMinute.ContainsKey(minuteKey)) RequestsPerMinute[minuteKey] = 0;
            RequestsPerMinute[minuteKey]++;

            if (!RequestsPerHour.ContainsKey(hourKey)) RequestsPerHour[hourKey] = 0;
            RequestsPerHour[hourKey]++;

            if (method == "GET")
            {
                if (!GetPerMinute.ContainsKey(minuteKey)) GetPerMinute[minuteKey] = 0;
                GetPerMinute[minuteKey]++;
                if (!GetPerHour.ContainsKey(hourKey)) GetPerHour[hourKey] = 0;
                GetPerHour[hourKey]++;
            }
            else
            {
                if (!PostPerMinute.ContainsKey(minuteKey)) PostPerMinute[minuteKey] = 0;
                PostPerMinute[minuteKey]++;
                if (!PostPerHour.ContainsKey(hourKey)) PostPerHour[hourKey] = 0;
                PostPerHour[hourKey]++;
            }
        }

        public void ResetStats()
        {
            lock (_lock)
            {
                TotalRequests = 0;
                GetRequests = 0;
                PostRequests = 0;
                _processingTimes.Clear();
                LogEntries.Clear();
                RequestsPerMinute.Clear();
                GetPerMinute.Clear();
                PostPerMinute.Clear();
                RequestsPerHour.Clear();
                GetPerHour.Clear();
                PostPerHour.Clear();
            }
        }
    }
}
