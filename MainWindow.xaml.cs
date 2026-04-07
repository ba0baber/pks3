using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Newtonsoft.Json;

namespace HttpMonitor
{
    public class MinuteStat
    {
        public string Minute { get; set; } = "";
        public int Total { get; set; }
        public int Get { get; set; }
        public int Post { get; set; }
    }

    public partial class MainWindow : Window
    {
        private readonly HttpMonitorServer _server = new();
        private readonly HttpClient _httpClient;
        private DateTime _startTime;
        private readonly DispatcherTimer _uptimeTimer = new();
        private readonly DispatcherTimer _statsTimer = new();
        private readonly ObservableCollection<MinuteStat> _minuteStats = new();

        public MainWindow()
        {
            InitializeComponent();

            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

            dgAnalytics.ItemsSource = _minuteStats;
            dgMessages.ItemsSource = _server.Messages;

            _server.OnRequestLogged += entry => Dispatcher.Invoke(() =>
            {
                AppendLog(FormatEntry(entry));
                UpdateStats();
            });

            _uptimeTimer.Interval = TimeSpan.FromSeconds(1);
            _uptimeTimer.Tick += (_, _) =>
            {
                if (_server.IsRunning)
                    tbUptime.Text = (DateTime.Now - _startTime).ToString(@"hh\:mm\:ss");
            };

            _statsTimer.Interval = TimeSpan.FromSeconds(5);
            _statsTimer.Tick += (_, _) => RefreshMinuteStats();
            _statsTimer.Start();

            AppendLog("═══════════════════════════════════════════");
            AppendLog("  HTTP Monitor запущен. Версия 1.0");
            AppendLog("  Есина В.Д. | ЭФБО-07-24");
            AppendLog("═══════════════════════════════════════════");
            AppendLog("  Нажмите «Запустить» для начала работы.");
            AppendLog("");
        }

        // ── СЕРВЕР ──────────────────────────────────────

        private async void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(tbPort.Text.Trim(), out int port) || port < 1 || port > 65535)
            {
                AppendLog("[ОШИБКА] Неверный порт!");
                return;
            }

            try
            {
                btnStart.IsEnabled = false;
                AppendLog($"[INFO] Запуск сервера на порту {port}...");
                await _server.StartAsync(port);

                btnStop.IsEnabled = true;
                tbPort.IsEnabled = false;
                _startTime = DateTime.Now;
                _uptimeTimer.Start();

                tbStatus.Text = $"● Сервер работает  :  порт {port}";
                tbStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x4E, 0xC9, 0x94));

                AppendLog($"[OK] Сервер запущен: http://localhost:{port}/");
                AppendLog($"[INFO] GET  http://localhost:{port}/  — статус сервера");
                AppendLog($"[INFO] POST http://localhost:{port}/  — {{\"message\":\"...\"}}");
                AppendLog($"[INFO] Логи автоматически пишутся в файл logs.txt");
                AppendLog("");
            }
            catch (Exception ex)
            {
                btnStart.IsEnabled = true;
                AppendLog($"[ОШИБКА] {ex.Message}");
            }
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            _server.Stop();
            btnStart.IsEnabled = true;
            btnStop.IsEnabled = false;
            tbPort.IsEnabled = true;
            _uptimeTimer.Stop();
            tbStatus.Text = "● Сервер остановлен";
            tbStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            AppendLog("[INFO] Сервер остановлен.");
        }

        // ── КЛИЕНТ ──────────────────────────────────────

        private async void BtnSend_Click(object sender, RoutedEventArgs e)
        {
            await SendRequest(tbUrl.Text.Trim(), (cbMethod.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "GET", tbBody.Text.Trim());
        }

        private async void BtnQuick_Click(object sender, RoutedEventArgs e)
        {
            string tag = ((Button)sender).Tag?.ToString() ?? "";
            string port = tbPort.Text.Trim();
            switch (tag)
            {
                case "get_local":    await SendRequest($"http://localhost:{port}/", "GET", ""); break;
                case "post_local":   await SendRequest($"http://localhost:{port}/", "POST", "{\"message\": \"Тестовое сообщение от клиента\"}"); break;
                case "get_external": await SendRequest("https://jsonplaceholder.typicode.com/posts/1", "GET", ""); break;
                case "get_invalid":  await SendRequest("http://localhost:9999/nonexistent", "GET", ""); break;
                case "post_empty":   await SendRequest($"http://localhost:{port}/", "POST", ""); break;
                case "post_bad":     await SendRequest($"http://localhost:{port}/", "POST", "это не json { broken {{"); break;
            }
        }

        private async Task SendRequest(string url, string method, string body)
        {
            if (string.IsNullOrWhiteSpace(url)) { tbResp.Text = "[ОШИБКА] URL пустой."; return; }
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            {
                tbResp.Text = $"[ОШИБКА] Некорректный URL: {url}";
                return;
            }

            btnSend.IsEnabled = false;
            tbResp.Text = "⏳ Отправка запроса...";
            tbRespStatus.Text = "Ожидание...";
            tbRespStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFA, 0xCC, 0x15));
            tbRespTime.Text = "—";

            var sw = Stopwatch.StartNew();
            try
            {
                HttpResponseMessage response;
                if (method == "POST")
                {
                    var content = new StringContent(body, Encoding.UTF8, "application/json");
                    response = await _httpClient.PostAsync(url, content);
                }
                else
                {
                    response = await _httpClient.GetAsync(url);
                }
                sw.Stop();

                string respBody = await response.Content.ReadAsStringAsync();
                try { respBody = JsonConvert.SerializeObject(JsonConvert.DeserializeObject(respBody), Formatting.Indented); } catch { }

                int code = (int)response.StatusCode;
                tbRespStatus.Text = $"{code} {response.StatusCode}";
                tbRespStatus.Foreground = code < 300
                    ? new SolidColorBrush(Color.FromRgb(0x4E, 0xC9, 0x94))
                    : code < 500
                        ? new SolidColorBrush(Color.FromRgb(0xFA, 0xCC, 0x15))
                        : new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
                tbRespTime.Text = $"{sw.ElapsedMilliseconds} ms";

                var sb = new StringBuilder();
                sb.AppendLine($"── {method} {url}");
                sb.AppendLine($"── HTTP {code} {response.StatusCode} ({sw.ElapsedMilliseconds}ms)");
                sb.AppendLine("── Заголовки ответа:");
                foreach (var h in response.Headers) sb.AppendLine($"   {h.Key}: {string.Join(", ", h.Value)}");
                sb.AppendLine();
                sb.AppendLine("── Тело ответа:");
                sb.AppendLine(respBody);
                tbResp.Text = sb.ToString();
            }
            catch (TaskCanceledException)
            {
                sw.Stop();
                tbRespStatus.Text = "Таймаут";
                tbRespStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
                tbRespTime.Text = $"{sw.ElapsedMilliseconds} ms";
                tbResp.Text = $"[ОШИБКА] Таймаут (15 сек). Сервер не запущен или неверный порт.\nURL: {url}";
            }
            catch (HttpRequestException ex)
            {
                sw.Stop();
                tbRespStatus.Text = "Сетевая ошибка";
                tbRespStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
                tbRespTime.Text = $"{sw.ElapsedMilliseconds} ms";
                tbResp.Text = $"[ОШИБКА] {ex.Message}\nURL: {url}\n\nВозможные причины:\n  • Сервер не запущен\n  • Неверный адрес / порт";
            }
            catch (Exception ex)
            {
                sw.Stop();
                tbRespStatus.Text = "Ошибка";
                tbRespStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
                tbResp.Text = $"[ОШИБКА] {ex.GetType().Name}: {ex.Message}";
            }
            finally { btnSend.IsEnabled = true; }
        }

        // ── ЛОГИ ────────────────────────────────────────

        private void AppendLog(string text)
        {
            tbLog.AppendText(text + "\n");
            tbLog.ScrollToEnd();

            try { File.AppendAllText("logs.txt", text + "\n", Encoding.UTF8); } catch { }
        }

        private string FormatEntry(LogEntry e)
        {
            string icon = e.StatusCode < 300 ? "[OK ]" : e.StatusCode < 500 ? "[WRN]" : "[ERR]";
            return $"[{e.Time:HH:mm:ss}] {icon} {e.Method,-4} {e.Url} → {e.StatusCode} ({e.ProcessingMs:F1}ms)" +
                   (string.IsNullOrWhiteSpace(e.Body) ? "" : $"\n  Body: {e.Body}");
        }

        private void BtnClearLog_Click(object sender, RoutedEventArgs e)
        {
            tbLog.Clear();
            AppendLog("[INFO] Лог очищен.");
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dlg = new SaveFileDialog
                {
                    FileName = $"logs_{DateTime.Now:yyyyMMdd_HHmmss}.txt",
                    Filter = "Текстовые файлы (*.txt)|*.txt|Все файлы (*.*)|*.*"
                };
                if (dlg.ShowDialog() == true)
                {
                    var sb = new StringBuilder();
                    sb.AppendLine($"HTTP Monitor — Лог запросов");
                    sb.AppendLine($"Сохранено: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                    sb.AppendLine(new string('═', 60));
                    foreach (var entry in _server.LogEntries)
                    {
                        sb.AppendLine($"\n[{entry.Time:yyyy-MM-dd HH:mm:ss.fff}]");
                        sb.AppendLine($"  Метод:  {entry.Method}");
                        sb.AppendLine($"  URL:    {entry.Url}");
                        sb.AppendLine($"  Статус: {entry.StatusCode}");
                        sb.AppendLine($"  Время:  {entry.ProcessingMs:F2} мс");
                        if (!string.IsNullOrWhiteSpace(entry.Body))
                            sb.AppendLine($"  Тело:   {entry.Body}");
                    }
                    File.WriteAllText(dlg.FileName, sb.ToString(), Encoding.UTF8);
                    AppendLog($"[OK] Логи сохранены: {dlg.FileName}");
                }
            }
            catch (Exception ex) { AppendLog($"[ОШИБКА] {ex.Message}"); }
        }

        private void CbFilter_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_server == null || tbLog == null) return;
            string filter = (cbFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Все запросы";
            tbLog.Clear();
            var entries = _server.LogEntries.AsEnumerable();
            entries = filter switch
            {
                "Только GET" => entries.Where(x => x.Method == "GET"),
                "Только POST" => entries.Where(x => x.Method == "POST"),
                "Ошибки (4xx/5xx)" => entries.Where(x => x.StatusCode >= 400),
                _ => entries
            };
            AppendLog($"[Фильтр: {filter}] Найдено: {entries.Count()}");
            AppendLog(new string('─', 50));
            foreach (var en in entries) AppendLog(FormatEntry(en));
        }

        // ── СТАТИСТИКА ──────────────────────────────────

        private void UpdateStats()
        {
            tbTotal.Text = _server.TotalRequests.ToString();
            tbGet.Text = _server.GetRequests.ToString();
            tbPost.Text = _server.PostRequests.ToString();
            tbAvg.Text = $"{_server.AverageProcessingMs:F0} ms";
            tbMsgCount.Text = $"{_server.Messages.Count} сообщений";
            tbStatTotal.Text = _server.TotalRequests.ToString();
            tbStatGet.Text = _server.GetRequests.ToString();
            tbStatPost.Text = _server.PostRequests.ToString();
            tbMsgCountTab.Text = $"({_server.Messages.Count})";
        }

        private void RefreshMinuteStats()
        {
            _minuteStats.Clear();
            var now = DateTime.Now;
            for (int i = 19; i >= 0; i--)
            {
                string key = now.AddMinutes(-i).ToString("HH:mm");
                int total = _server.RequestsPerMinute.TryGetValue(key, out var t) ? t : 0;
                int get = _server.GetPerMinute.TryGetValue(key, out var g) ? g : 0;
                int post = _server.PostPerMinute.TryGetValue(key, out var p) ? p : 0;
                if (total > 0)
                    _minuteStats.Add(new MinuteStat { Minute = key, Total = total, Get = get, Post = post });
            }
            DrawChart();
        }

        private void ChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawChart();

        private void DrawChart()
        {
            chartCanvas.Children.Clear();
            if (_minuteStats.Count == 0) return;

            double w = chartCanvas.ActualWidth;
            double h = chartCanvas.ActualHeight;
            if (w < 10 || h < 10) return;

            int maxVal = _minuteStats.Max(s => s.Total);
            if (maxVal == 0) return;

            double padL = 32, padR = 8, padT = 8, padB = 24;
            double chartW = w - padL - padR;
            double chartH = h - padT - padB;

            // горизонтальные линии сетки
            for (int i = 0; i <= 4; i++)
            {
                double y = padT + chartH - (chartH * i / 4);
                var line = new System.Windows.Shapes.Line
                {
                    X1 = padL, Y1 = y, X2 = padL + chartW, Y2 = y,
                    Stroke = new SolidColorBrush(Color.FromRgb(0x3B, 0x3B, 0x52)),
                    StrokeThickness = 1
                };
                chartCanvas.Children.Add(line);

                var lbl = new TextBlock
                {
                    Text = ((int)(maxVal * i / 4)).ToString(),
                    Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
                    FontSize = 10
                };
                Canvas.SetLeft(lbl, 0);
                Canvas.SetTop(lbl, y - 7);
                chartCanvas.Children.Add(lbl);
            }

            int n = _minuteStats.Count;
            double groupW = chartW / n;
            double barW = Math.Max(4, groupW * 0.25);

            for (int i = 0; i < n; i++)
            {
                var s = _minuteStats[i];
                double x = padL + i * groupW + groupW / 2;

                // Всего
                DrawBar(x - barW, padT, barW, chartH, s.Total, maxVal, Color.FromRgb(0x4E, 0xC9, 0x94));
                // GET
                DrawBar(x, padT, barW, chartH, s.Get, maxVal, Color.FromRgb(0x5B, 0x9C, 0xF6));
                // POST
                DrawBar(x + barW, padT, barW, chartH, s.Post, maxVal, Color.FromRgb(0xFA, 0xCC, 0x15));

                // подпись минуты
                var lbl = new TextBlock
                {
                    Text = s.Minute,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
                    FontSize = 10
                };
                Canvas.SetLeft(lbl, padL + i * groupW + groupW / 2 - 14);
                Canvas.SetTop(lbl, h - padB + 4);
                chartCanvas.Children.Add(lbl);
            }
        }

        private void DrawBar(double x, double padT, double barW, double chartH, int val, int maxVal, Color color)
        {
            if (val <= 0) return;
            double barH = chartH * val / maxVal;
            var rect = new System.Windows.Shapes.Rectangle
            {
                Width = Math.Max(2, barW - 1),
                Height = barH,
                Fill = new SolidColorBrush(color),
                RadiusX = 2, RadiusY = 2
            };
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, padT + chartH - barH);
            chartCanvas.Children.Add(rect);
        }

        private void CbMethod_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (tbBody == null) return;
            bool isPost = (cbMethod.SelectedItem as ComboBoxItem)?.Content?.ToString() == "POST";
            tbBody.IsEnabled = isPost;
            if (!isPost) tbBody.Text = "(не используется для GET)";
            else if (tbBody.Text == "(не используется для GET)")
                tbBody.Text = "{\"message\": \"Привет, сервер!\"}";
        }

        private void BtnClearMsg_Click(object sender, RoutedEventArgs e)
        {
            _server.Messages.Clear();
            UpdateStats();
            AppendLog("[INFO] Сообщения очищены.");
        }

        protected override void OnClosed(EventArgs e)
        {
            _server.Stop();
            _httpClient.Dispose();
            base.OnClosed(e);
        }
    }
}
