using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace QuotaRadar
{
    public class QuotaWindow
    {
        public string Key;
        public string Label;
        public string WindowKind;
        public string Group;
        public double RemainingPercent;
        public double UsedPercent;
        public bool HasUsedPercent;
        public DateTimeOffset? ResetAt;
        public long? WindowSeconds;
    }

    public class ResetCard
    {
        public string Id;
        public string Title;
        public DateTimeOffset? ExpiresAt;
    }

    public class ResetCardsInfo
    {
        public int Count;
        public List<ResetCard> Cards = new List<ResetCard>();
        public ResetCard Nearest;
        public bool Partial;
        public string Error;
    }

    public class ChatGptState
    {
        public bool Ok;
        public bool Stale;
        public string Error;
        public string PlanType;
        public string PlanLabel;
        public string Source;
        public List<QuotaWindow> Windows = new List<QuotaWindow>();
        public ResetCardsInfo ResetCards = new ResetCardsInfo();
    }

    public class GeminiState
    {
        public bool Ok;
        public bool Stale;
        public string Error;
        public string Source = "Antigravity CLI";
        public string Plan;
        public List<QuotaWindow> Windows = new List<QuotaWindow>();
    }

    public class OpenCodeState
    {
        public bool Ok;
        public bool Stale;
        public string Error;
        public string Source = "OpenCode Go";
        public List<QuotaWindow> Windows = new List<QuotaWindow>();
    }

    public class TiboPost
    {
        public string Id;
        public string Url;
        public string Text;
        public string OriginalText;
        public DateTimeOffset? At;
        public bool IsReply;
        public bool ResetRelated;
    }

    public class TiboOfficial
    {
        public string Id;
        public string Summary;
        public string Url;
        public DateTimeOffset? At;
        public bool Confirmed;
        public string WindowLabel;
        public DateTimeOffset? WindowStart;
        public DateTimeOffset? WindowEnd;
    }

    public class TiboAlert
    {
        public string Id;
        public string State;
        public string Summary;
        public string Url;
        public DateTimeOffset? At;
    }

    public class TiboState
    {
        public bool Ok;
        public bool Stale;
        public string Error;
        public string FeedError;
        public string Status = "idle";
        public string Source = "codex-reset.com";
        public TiboOfficial Official;
        public string TeaseId;
        public string TeaseTier;
        public string TeaseQuote;
        public string TeaseUrl;
        public DateTimeOffset? TeaseAt;
        public TiboAlert LatestAlert;
        public DateTimeOffset? LastResetAt;
        public DateTimeOffset? ScheduledResetAt;
        public DateTimeOffset? NextResetAt;
        public int? H24;
        public int? H48;
        public string ProbabilitySource;
        public string TimeWindowLabel;
        public string TimeWindowTimezone;
        public string Summary;
        public List<TiboPost> Posts = new List<TiboPost>();
    }

    public class AlertItem
    {
        public string Id;
        public string Kind;
        public string Priority;
        public string Title;
        public string Body;
        public DateTimeOffset At;
    }

    public class AppSnapshot
    {
        public ChatGptState ChatGpt;
        public OpenCodeState OpenCode;
        public GeminiState Gemini;
        public TiboState Tibo;
        public List<AlertItem> Alerts = new List<AlertItem>();
        public DateTimeOffset UpdatedAt;
        public bool Loading;
        public string Error;
    }

    public class RefreshResult
    {
        public AppSnapshot Snapshot;
        public List<AlertItem> NewAlerts = new List<AlertItem>();
    }

    public class PersistedAlert
    {
        public string Id;
        public string Kind;
        public string Priority;
        public string Title;
        public string Body;
        public long AtMs;
    }

    public class PersistedState
    {
        public Dictionary<string, long> Alerted = new Dictionary<string, long>();
        public List<PersistedAlert> Alerts = new List<PersistedAlert>();
    }

    public class QuotaCore
    {
        private const int LowQuotaPercent = 10;
        private const int PreResetMinutes = 10;
        private const int CardExpiryHours = 48;
        private const long RecentTiboAlertMs = 24L * 60 * 60 * 1000;
        private const int StateVersion = 1;

        private static readonly string UsageUrl = QuotaLinks.ChatGptUsage;
        private static readonly string CreditsUrl = QuotaLinks.ChatGptResetCredits;
        private static readonly string OpenCodeUsageUrl = QuotaLinks.OpenCodeUsage;
        private static readonly string TiboForecastUrl = QuotaLinks.TiboForecast;
        private static readonly string TiboFeedUrl = QuotaLinks.TiboFeed;

        private readonly string stateFile;
        private readonly string logFile;
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        private readonly HashSet<string> alerted = new HashSet<string>();
        private readonly List<AlertItem> alertList = new List<AlertItem>();
        private readonly List<PersistedAlert> persistedAlerts = new List<PersistedAlert>();
        private ChatGptState lastChatGpt;
        private GeminiState lastGemini;
        private OpenCodeState lastOpenCode;
        private TiboState lastTibo;
        private string proxyUrl;

        static QuotaCore()
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                ServicePointManager.Expect100Continue = false;
            }
            catch
            {
            }
        }

        public QuotaCore()
        {
            string overrideDir = Environment.GetEnvironmentVariable("QUOTA_RADAR_DATA");
            string dir = string.IsNullOrEmpty(overrideDir)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuotaRadar")
                : overrideDir;
            Directory.CreateDirectory(dir);
            stateFile = Path.Combine(dir, "state.json");
            logFile = Path.Combine(dir, "log.txt");
            proxyUrl = DetectProxyUrl();
            LoadState();
        }

        public string ProxyUrl
        {
            get { return proxyUrl; }
        }

        public string StateFile
        {
            get { return stateFile; }
        }

        public string LogFile
        {
            get { return logFile; }
        }

        public void Log(string message)
        {
            try
            {
                File.AppendAllText(logFile, string.Format(CultureInfo.InvariantCulture, "{0} {1}{2}", DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), message, Environment.NewLine), Encoding.UTF8);
            }
            catch
            {
            }
        }

        private void LoadState()
        {
            try
            {
                if (!File.Exists(stateFile)) return;
                string text = File.ReadAllText(stateFile, Encoding.UTF8);
                PersistedState persisted = serializer.Deserialize<PersistedState>(text);
                if (persisted == null) return;
                long cutoff = ToUnixMs(DateTimeOffset.UtcNow.AddDays(-14));
                if (persisted.Alerted != null)
                {
                    foreach (KeyValuePair<string, long> pair in persisted.Alerted)
                    {
                        if (pair.Value >= cutoff) alerted.Add(pair.Key);
                    }
                }
                if (persisted.Alerts != null)
                {
                    foreach (PersistedAlert item in persisted.Alerts)
                    {
                        if (item == null) continue;
                        alertList.Add(new AlertItem
                        {
                            Id = item.Id,
                            Kind = item.Kind,
                            Priority = item.Priority,
                            Title = item.Title,
                            Body = item.Body,
                            At = FromUnixMs(item.AtMs)
                        });
                    }
                    if (alertList.Count > 20)
                    {
                        alertList.RemoveRange(0, alertList.Count - 20);
                    }
                }
            }
            catch (Exception ex)
            {
                Log("load state failed: " + ex.Message);
            }
        }

        private void SaveState()
        {
            try
            {
                PersistedState persisted = new PersistedState();
                persisted.Alerted = new Dictionary<string, long>();
                long now = ToUnixMs(DateTimeOffset.UtcNow);
                foreach (string id in alerted)
                {
                    persisted.Alerted[id] = now;
                }
                persisted.Alerts = new List<PersistedAlert>();
                foreach (AlertItem item in alertList)
                {
                    persisted.Alerts.Add(new PersistedAlert
                    {
                        Id = item.Id,
                        Kind = item.Kind,
                        Priority = item.Priority,
                        Title = item.Title,
                        Body = item.Body,
                        AtMs = ToUnixMs(item.At)
                    });
                }
                string temp = stateFile + ".tmp";
                File.WriteAllText(temp, serializer.Serialize(persisted), Encoding.UTF8);
                if (File.Exists(stateFile)) File.Delete(stateFile);
                File.Move(temp, stateFile);
            }
            catch (Exception ex)
            {
                Log("save state failed: " + ex.Message);
            }
        }

        // ── generic helpers ────────────────────────────────────────────────

        private static long ToUnixMs(DateTimeOffset value)
        {
            return (value.ToUniversalTime() - new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero)).Ticks / TimeSpan.TicksPerMillisecond;
        }

        private static DateTimeOffset FromUnixMs(long ms)
        {
            return new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMilliseconds(ms);
        }

        private static DateTimeOffset? FromUnixSeconds(double? seconds)
        {
            if (!seconds.HasValue) return null;
            return new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(seconds.Value);
        }

        private static DateTimeOffset? ParseDate(object value)
        {
            if (value == null) return null;
            if (value is DateTimeOffset) return (DateTimeOffset)value;
            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(text)) return null;
            DateTimeOffset parsed;
            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out parsed))
            {
                return parsed;
            }
            return null;
        }

        private static object Get(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key)) return null;
            return dict[key];
        }

        private static Dictionary<string, object> AsDict(object value)
        {
            return value as Dictionary<string, object>;
        }

        private static object[] AsArray(object value)
        {
            object[] array = value as object[];
            if (array != null) return array;
            if (value == null || value is string) return null;
            System.Collections.IEnumerable enumerable = value as System.Collections.IEnumerable;
            if (enumerable == null) return null;
            List<object> items = new List<object>();
            foreach (object item in enumerable) items.Add(item);
            return items.ToArray();
        }

        private static string AsString(object value)
        {
            if (value == null) return null;
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static double? AsDouble(object value)
        {
            if (value == null) return null;
            double number;
            if (double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out number)) return number;
            return null;
        }

        private static long? AsLong(object value)
        {
            double? number = AsDouble(value);
            if (!number.HasValue) return null;
            return (long?)Convert.ToInt64(number.Value);
        }

        private static bool AsBool(object value)
        {
            if (value is bool) return (bool)value;
            string text = AsString(value);
            bool parsed;
            if (!string.IsNullOrEmpty(text) && bool.TryParse(text, out parsed)) return parsed;
            return false;
        }

        private static bool HasText(string value)
        {
            return !string.IsNullOrWhiteSpace(value);
        }

        public static string FormatLocal(DateTimeOffset? value)
        {
            if (!value.HasValue) return "—";
            return value.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        public static string FormatShort(DateTimeOffset? value)
        {
            if (!value.HasValue) return "—";
            DateTimeOffset local = value.Value.ToLocalTime();
            return local.Year == DateTimeOffset.Now.Year
                ? local.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
                : local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        public static string FormatDistance(DateTimeOffset? value)
        {
            if (!value.HasValue) return "";
            TimeSpan diff = value.Value - DateTimeOffset.Now;
            if (diff.TotalSeconds <= 0) return "已到时间";
            int totalMinutes = (int)Math.Ceiling(diff.TotalMinutes);
            int days = totalMinutes / 1440;
            int hours = (totalMinutes % 1440) / 60;
            int minutes = totalMinutes % 60;
            if (days > 0) return string.Format(CultureInfo.InvariantCulture, "{0} 天 {1} 小时", days, hours);
            if (hours > 0) return string.Format(CultureInfo.InvariantCulture, "{0} 小时 {1} 分", hours, minutes);
            return string.Format(CultureInfo.InvariantCulture, "{0} 分钟", minutes);
        }

        public static string FormatAgo(DateTimeOffset? value)
        {
            if (!value.HasValue) return "";
            TimeSpan diff = DateTimeOffset.Now - value.Value;
            if (diff.TotalSeconds < 0) return FormatDistance(value);
            int minutes = (int)Math.Floor(diff.TotalMinutes);
            if (minutes < 1) return "刚刚";
            if (minutes < 60) return string.Format(CultureInfo.InvariantCulture, "{0} 分钟前", minutes);
            int hours = minutes / 60;
            if (hours < 48) return string.Format(CultureInfo.InvariantCulture, "{0} 小时前", hours);
            return string.Format(CultureInfo.InvariantCulture, "{0} 天前", hours / 24);
        }

        public static string FormatPercent(double value)
        {
            double clamped = Math.Max(0, Math.Min(100, value));
            double rounded = Math.Round(clamped, 1);
            return rounded == Math.Floor(rounded)
                ? string.Format(CultureInfo.InvariantCulture, "{0}%", (int)rounded)
                : string.Format(CultureInfo.InvariantCulture, "{0:0.0}%", rounded);
        }

        private static string Truncate(string text, int limit)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string value = System.Text.RegularExpressions.Regex.Replace(text, "\\s+", " ").Trim();
            if (value.Length <= limit) return value;
            return value.Substring(0, Math.Max(0, limit - 1)) + "…";
        }

        private static string PlanLabel(string plan)
        {
            if (string.IsNullOrEmpty(plan)) return "未知套餐";
            string key = plan.ToLowerInvariant();
            switch (key)
            {
                case "plus": return "Plus";
                case "pro": return "Pro";
                case "prolite": return "Pro Lite";
                case "team": return "Team";
                case "enterprise": return "Enterprise";
                case "free": return "Free";
                case "go": return "Go";
                case "edu": return "Edu";
                default: return plan;
            }
        }

        private static string WindowLabel(long? seconds)
        {
            if (!seconds.HasValue) return "额度窗口";
            long value = seconds.Value;
            if (value == 18000) return "5 小时";
            if (value == 604800) return "周";
            if (value > 0 && value % 86400 == 0) return string.Format(CultureInfo.InvariantCulture, "{0} 天", value / 86400);
            if (value > 0 && value % 3600 == 0) return string.Format(CultureInfo.InvariantCulture, "{0} 小时", value / 3600);
            if (value > 0 && value % 60 == 0) return string.Format(CultureInfo.InvariantCulture, "{0} 分钟", value / 60);
            return string.Format(CultureInfo.InvariantCulture, "{0} 秒", value);
        }

        private static string WindowKey(long? seconds)
        {
            if (seconds.HasValue && seconds.Value == 18000) return "5h";
            if (seconds.HasValue && seconds.Value == 604800) return "weekly";
            return string.Format(CultureInfo.InvariantCulture, "window-{0}", seconds.HasValue ? seconds.Value : 0);
        }

        // ── proxy ──────────────────────────────────────────────────────────

        public static string DetectProxyUrl()
        {
            string env = Environment.GetEnvironmentVariable("HTTPS_PROXY");
            if (string.IsNullOrEmpty(env)) env = Environment.GetEnvironmentVariable("https_proxy");
            if (string.IsNullOrEmpty(env)) env = Environment.GetEnvironmentVariable("ALL_PROXY");
            if (string.IsNullOrEmpty(env)) env = Environment.GetEnvironmentVariable("all_proxy");
            if (string.IsNullOrEmpty(env)) env = Environment.GetEnvironmentVariable("HTTP_PROXY");
            if (string.IsNullOrEmpty(env)) env = Environment.GetEnvironmentVariable("http_proxy");
            if (string.IsNullOrEmpty(env))
            {
                try
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                    {
                        if (key != null)
                        {
                            object enabled = key.GetValue("ProxyEnable");
                            if (enabled != null && Convert.ToInt32(enabled) == 1)
                            {
                                env = Convert.ToString(key.GetValue("ProxyServer"));
                            }
                        }
                    }
                }
                catch
                {
                }
            }
            return NormalizeProxy(env);
        }

        private static string NormalizeProxy(string raw)
        {
            string value = (raw ?? "").Trim();
            if (value.Length == 0) return null;
            if (value.IndexOf('=') >= 0)
            {
                string https = null;
                string http = null;
                string socks = null;
                foreach (string part in value.Split(';'))
                {
                    int idx = part.IndexOf('=');
                    if (idx <= 0) continue;
                    string key = part.Substring(0, idx).Trim().ToLowerInvariant();
                    string val = part.Substring(idx + 1).Trim();
                    if (key == "https") https = val;
                    else if (key == "http") http = val;
                    else if (key == "socks") socks = val;
                }
                value = https ?? http ?? socks ?? "";
            }
            if (value.Length == 0) return null;
            if (value.IndexOf("://", StringComparison.Ordinal) < 0) value = "http://" + value;
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri)) return null;
            if (uri.Scheme != "http" && uri.Scheme != "https") return null;
            return uri.ToString();
        }

        private HttpClientHandler CreateHandler(bool useProxy)
        {
            HttpClientHandler handler = new HttpClientHandler();
            handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            if (useProxy)
            {
                if (string.IsNullOrEmpty(proxyUrl)) throw new InvalidOperationException("未检测到系统代理");
                handler.UseProxy = true;
                handler.Proxy = new WebProxy(proxyUrl);
            }
            else
            {
                handler.UseProxy = false;
            }
            return handler;
        }

        private Dictionary<string, object> DownloadJson(string url, Dictionary<string, string> headers, bool useProxy, out string error)
        {
            error = null;
            try
            {
                using (HttpClientHandler handler = CreateHandler(useProxy))
                using (HttpClient client = new HttpClient(handler))
                {
                    client.Timeout = TimeSpan.FromSeconds(20);
                    HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.TryAddWithoutValidation("Accept", "application/json");
                    request.Headers.TryAddWithoutValidation("User-Agent", "QuotaRadar/1.0");
                    if (headers != null)
                    {
                        foreach (KeyValuePair<string, string> pair in headers)
                        {
                            if (string.Equals(pair.Key, "Authorization", StringComparison.OrdinalIgnoreCase) || string.Equals(pair.Key, "ChatGPT-Account-Id", StringComparison.OrdinalIgnoreCase))
                            {
                                request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
                            }
                        }
                    }
                    HttpResponseMessage response = client.SendAsync(request).GetAwaiter().GetResult();
                    string text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    if (!response.IsSuccessStatusCode)
                    {
                        error = string.Format(CultureInfo.InvariantCulture, "HTTP {0}", (int)response.StatusCode);
                        return null;
                    }
                    object parsed = serializer.DeserializeObject(text);
                    Dictionary<string, object> dict = parsed as Dictionary<string, object>;
                    if (dict == null)
                    {
                        error = "响应不是 JSON 对象";
                        return null;
                    }
                    return dict;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private Dictionary<string, object> GetJson(string url, Dictionary<string, string> headers, bool preferProxy, out string error)
        {
            error = null;
            List<bool> attempts = new List<bool>();
            if (preferProxy && !string.IsNullOrEmpty(proxyUrl)) attempts.Add(true);
            attempts.Add(false);
            if (!preferProxy && !string.IsNullOrEmpty(proxyUrl)) attempts.Add(true);
            string lastError = null;
            foreach (bool useProxy in attempts)
            {
                string attemptError;
                Dictionary<string, object> result = DownloadJson(url, headers, useProxy, out attemptError);
                if (result != null) return result;
                lastError = attemptError;
            }
            error = lastError ?? "请求失败";
            return null;
        }

        // ── Codex login ────────────────────────────────────────────────────

        private static string ReadUserEnvironment(string name)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey("Environment"))
                {
                    if (key != null)
                    {
                        object value = key.GetValue(name);
                        if (value != null) return Convert.ToString(value);
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static long? JwtExpiry(string token)
        {
            try
            {
                string[] parts = (token ?? "").Split('.');
                if (parts.Length < 2) return null;
                string payload = parts[1].Replace('-', '+').Replace('_', '/');
                while (payload.Length % 4 != 0) payload += "=";
                string json = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
                JavaScriptSerializer local = new JavaScriptSerializer();
                Dictionary<string, object> data = local.Deserialize<Dictionary<string, object>>(json);
                double? exp = AsDouble(Get(data, "exp"));
                return exp.HasValue ? (long?)Convert.ToInt64(exp.Value) : null;
            }
            catch
            {
                return null;
            }
        }

        private class AuthInfo
        {
            public string AccessToken;
            public string AccountId;
            public string Error;
            public string Source;
        }

        private AuthInfo ReadCodexAuth()
        {
            List<string> homes = new List<string>();
            string envHome = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (!string.IsNullOrEmpty(envHome)) homes.Add(envHome.Trim('"'));
            string regHome = ReadUserEnvironment("CODEX_HOME");
            if (!string.IsNullOrEmpty(regHome)) homes.Add(regHome.Trim('"'));
            string profile = Environment.GetEnvironmentVariable("USERPROFILE");
            if (!string.IsNullOrEmpty(profile)) homes.Add(Path.Combine(profile, ".codex"));
            List<string> unique = new List<string>();
            foreach (string home in homes)
            {
                string full;
                try { full = Path.GetFullPath(home); } catch { continue; }
                if (!unique.Contains(full)) unique.Add(full);
            }
            string expiredFile = null;
            foreach (string home in unique)
            {
                string file = Path.Combine(home, "auth.json");
                if (!File.Exists(file)) continue;
                try
                {
                    string text = File.ReadAllText(file, Encoding.UTF8);
                    Dictionary<string, object> data = serializer.Deserialize<Dictionary<string, object>>(text);
                    Dictionary<string, object> tokens = AsDict(Get(data, "tokens"));
                    string access = AsString(Get(tokens, "access_token"));
                    if (string.IsNullOrEmpty(access)) continue;
                    long? exp = JwtExpiry(access);
                    long now = ToUnixMs(DateTimeOffset.UtcNow) / 1000;
                    if (exp.HasValue && exp.Value < now - 60)
                    {
                        expiredFile = file;
                        continue;
                    }
                    return new AuthInfo
                    {
                        AccessToken = access,
                        AccountId = AsString(Get(tokens, "account_id")) ?? "",
                        Source = "Codex 登录"
                    };
                }
                catch
                {
                }
            }
            if (expiredFile != null)
            {
                return new AuthInfo { Error = "Codex 登录已过期，请先在终端运行 codex login。", Source = "Codex 登录" };
            }
            return null;
        }

        // ── ChatGPT / Codex quota ──────────────────────────────────────────

        private QuotaWindow NormalizeChatGptWindow(Dictionary<string, object> raw, string fallbackKey)
        {
            if (raw == null) return null;
            long? seconds = AsLong(Get(raw, "limit_window_seconds"));
            double? used = AsDouble(Get(raw, "used_percent"));
            double usedValue = Math.Max(0, Math.Min(100, used ?? 0));
            double? resetSeconds = AsDouble(Get(raw, "reset_at"));
            DateTimeOffset? resetAt = null;
            if (resetSeconds.HasValue)
            {
                resetAt = FromUnixSeconds(resetSeconds.Value);
            }
            else
            {
                double? after = AsDouble(Get(raw, "reset_after_seconds"));
                if (after.HasValue) resetAt = DateTimeOffset.UtcNow.AddSeconds(after.Value);
            }
            return new QuotaWindow
            {
                Key = WindowKey(seconds) ?? fallbackKey,
                Label = WindowLabel(seconds),
                WindowSeconds = seconds,
                RemainingPercent = Math.Max(0, Math.Min(100, 100 - usedValue)),
                UsedPercent = usedValue,
                HasUsedPercent = used.HasValue,
                ResetAt = resetAt
            };
        }

        private ChatGptState FetchChatGpt()
        {
            AuthInfo auth = ReadCodexAuth();
            if (auth == null || string.IsNullOrEmpty(auth.AccessToken))
            {
                return new ChatGptState
                {
                    Ok = false,
                    Error = auth != null && !string.IsNullOrEmpty(auth.Error) ? auth.Error : "未找到 ChatGPT/Codex 登录。请先在终端运行 codex login。",
                    Source = auth != null ? auth.Source : null
                };
            }
            Dictionary<string, string> headers = new Dictionary<string, string>();
            headers["Authorization"] = "Bearer " + auth.AccessToken;
            if (!string.IsNullOrEmpty(auth.AccountId)) headers["ChatGPT-Account-Id"] = auth.AccountId;
            string usageError;
            Dictionary<string, object> usage = GetJson(UsageUrl, headers, true, out usageError);
            if (usage == null)
            {
                return new ChatGptState
                {
                    Ok = false,
                    Error = "读取 ChatGPT 额度失败：" + usageError,
                    Source = auth.Source
                };
            }
            string creditsError;
            Dictionary<string, object> credits = GetJson(CreditsUrl, headers, true, out creditsError);
            ChatGptState state = new ChatGptState();
            state.Ok = true;
            state.Source = auth.Source;
            state.PlanType = AsString(Get(usage, "plan_type"));
            state.PlanLabel = PlanLabel(state.PlanType);
            Dictionary<string, object> rate = AsDict(Get(usage, "rate_limit"));
            QuotaWindow primary = NormalizeChatGptWindow(AsDict(Get(rate, "primary_window")), "primary");
            QuotaWindow secondary = NormalizeChatGptWindow(AsDict(Get(rate, "secondary_window")), "secondary");
            if (primary != null) state.Windows.Add(primary);
            if (secondary != null && !state.Windows.Any(w => w.Key == secondary.Key)) state.Windows.Add(secondary);
            state.Windows = state.Windows.OrderBy(w => w.Key == "5h" ? 0 : w.Key == "weekly" ? 1 : 2).ToList();
            ResetCardsInfo cards = new ResetCardsInfo();
            cards.Count = 0;
            if (credits != null)
            {
                object[] rows = AsArray(Get(credits, "credits"));
                if (rows != null)
                {
                    foreach (object row in rows)
                    {
                        Dictionary<string, object> card = AsDict(row);
                        if (card == null) continue;
                        string status = AsString(Get(card, "status"));
                        if (!string.Equals(status, "available", StringComparison.OrdinalIgnoreCase)) continue;
                        bool supported = true;
                        object support = Get(card, "is_supported_by_plan");
                        if (support is bool) supported = (bool)support;
                        if (!supported) continue;
                        DateTimeOffset? expires = ParseDate(Get(card, "expires_at"));
                        if (!expires.HasValue || expires.Value <= DateTimeOffset.Now) continue;
                        cards.Cards.Add(new ResetCard
                        {
                            Id = AsString(Get(card, "id")) ?? "",
                            Title = AsString(Get(card, "title")) ?? AsString(Get(card, "description")) ?? "重置卡",
                            ExpiresAt = expires
                        });
                    }
                }
                cards.Cards = cards.Cards.OrderBy(c => c.ExpiresAt).ToList();
                long? count = AsLong(Get(credits, "available_count"));
                if (count.HasValue) cards.Count = Math.Max(0, (int)count.Value);
                else cards.Count = cards.Cards.Count;
            }
            else
            {
                cards.Partial = true;
                Dictionary<string, object> summary = AsDict(Get(usage, "rate_limit_reset_credits"));
                long? count = AsLong(Get(summary, "available_count"));
                cards.Count = count.HasValue ? Math.Max(0, (int)count.Value) : 0;
                cards.Error = creditsError;
            }
            if (cards.Count > 0 && cards.Cards.Count > 0) cards.Nearest = cards.Cards[0];
            state.ResetCards = cards;
            return state;
        }

        // ── Gemini via Antigravity CLI ─────────────────────────────────────

        private static string FindAgyCli()
        {
            List<string> candidates = new List<string>();
            string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (!string.IsNullOrEmpty(local)) candidates.Add(Path.Combine(local, "agy", "bin", "agy.exe"));
            string profile = Environment.GetEnvironmentVariable("USERPROFILE");
            if (!string.IsNullOrEmpty(profile)) candidates.Add(Path.Combine(profile, "AppData", "Local", "agy", "bin", "agy.exe"));
            candidates.Add("agy");
            foreach (string candidate in candidates)
            {
                if (candidate == "agy") return candidate;
                try { if (File.Exists(candidate)) return candidate; } catch { }
            }
            return "agy";
        }

        private GeminiState FetchGemini()
        {
            string cli = FindAgyCli();
            string stdout = "";
            string stderr = "";
            int exitCode = -1;
            string fixturePath = Environment.GetEnvironmentVariable("QUOTA_RADAR_AGY_FIXTURE");
            if (!string.IsNullOrEmpty(fixturePath) && File.Exists(fixturePath))
            {
                stdout = File.ReadAllText(fixturePath, Encoding.UTF8);
                stderr = "";
                exitCode = 0;
            }
            else
            {
                ProcessStartInfo info = new ProcessStartInfo();
                info.FileName = cli;
                info.Arguments = "--output-format json --print /usage";
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                info.StandardOutputEncoding = Encoding.UTF8;
                info.StandardErrorEncoding = Encoding.UTF8;
                if (!string.IsNullOrEmpty(proxyUrl))
                {
                    info.EnvironmentVariables["HTTPS_PROXY"] = proxyUrl;
                    info.EnvironmentVariables["HTTP_PROXY"] = proxyUrl;
                    info.EnvironmentVariables["https_proxy"] = proxyUrl;
                    info.EnvironmentVariables["http_proxy"] = proxyUrl;
                }
                try
                {
                    using (Process process = new Process())
                    {
                        process.StartInfo = info;
                        process.Start();
                        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
                        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
                        if (!process.WaitForExit(45000))
                        {
                            try { process.Kill(); } catch { }
                            return new GeminiState { Ok = false, Error = "Antigravity 额度查询超时（>45 秒）" };
                        }
                        stdout = stdoutTask.GetAwaiter().GetResult();
                        stderr = stderrTask.GetAwaiter().GetResult();
                        exitCode = process.ExitCode;
                    }
                }
                catch (Exception ex)
                {
                    return new GeminiState { Ok = false, Error = "启动 Antigravity CLI 失败：" + ex.Message };
                }
            }

            Dictionary<string, object> payload = null;
            try
            {
                string trimmed = (stdout ?? "").Trim();
                int start = trimmed.IndexOf('{');
                int end = trimmed.LastIndexOf('}');
                if (start >= 0 && end > start)
                {
                    payload = serializer.Deserialize<Dictionary<string, object>>(trimmed.Substring(start, end - start + 1));
                }
            }
            catch
            {
            }
            Log("agy exit=" + exitCode + " stdoutLen=" + (stdout ?? "").Length + " stderrLen=" + (stderr ?? "").Length + " payload=" + (payload == null ? "null" : "ok"));

            if (exitCode == 0 && payload != null)
            {
                string status = AsString(Get(payload, "status"));
                Dictionary<string, object> command = AsDict(Get(payload, "command"));
                string commandName = AsString(Get(command, "name"));
                if (string.Equals(status, "SUCCESS", StringComparison.OrdinalIgnoreCase) && string.Equals(commandName, "usage", StringComparison.OrdinalIgnoreCase))
                {
                    Dictionary<string, object> data = AsDict(Get(command, "data"));
                    object[] rawGroups = AsArray(Get(data, "groups"));
                    if (rawGroups == null) rawGroups = AsArray(Get(data, "quota_groups"));
                    GeminiState state = new GeminiState();
                    state.Ok = true;
                    state.Plan = AsString(Get(data, "plan_name")) ?? AsString(Get(data, "planName")) ?? AsString(Get(data, "tier")) ?? AsString(Get(data, "plan"));
                    List<QuotaWindow> geminiWindows = new List<QuotaWindow>();
                    List<QuotaWindow> allWindows = new List<QuotaWindow>();
                    if (rawGroups != null)
                    {
                        foreach (object rawGroup in rawGroups)
                        {
                            Dictionary<string, object> group = AsDict(rawGroup);
                            if (group == null) continue;
                            string groupName = AsString(Get(group, "name")) ?? AsString(Get(group, "display_name")) ?? AsString(Get(group, "id")) ?? "额度";
                            object[] rawBuckets = AsArray(Get(group, "buckets"));
                            if (rawBuckets == null) continue;
                            foreach (object rawBucket in rawBuckets)
                            {
                                Dictionary<string, object> bucket = AsDict(rawBucket);
                                if (bucket == null) continue;
                                double? fraction = AsDouble(Get(bucket, "remaining_fraction"));
                                if (!fraction.HasValue) fraction = AsDouble(Get(bucket, "remainingFraction"));
                                DateTimeOffset? resetAt = ParseDate(Get(bucket, "reset_time"));
                                if (!resetAt.HasValue) resetAt = ParseDate(Get(bucket, "resetTime"));
                                string bucketId = AsString(Get(bucket, "id")) ?? AsString(Get(bucket, "bucket_id")) ?? "";
                                string bucketName = AsString(Get(bucket, "name")) ?? AsString(Get(bucket, "display_name")) ?? AsString(Get(bucket, "description")) ?? "额度";
                                string windowRaw = (AsString(Get(bucket, "window")) ?? "").ToLowerInvariant();
                                string lowerId = bucketId.ToLowerInvariant();
                                string lowerName = bucketName.ToLowerInvariant();
                                string kind = "other";
                                if (windowRaw.Contains("weekly") || lowerId.Contains("weekly") || lowerName.Contains("weekly")) kind = "weekly";
                                else if (windowRaw == "5h" || lowerId.Contains("5h") || lowerName.Contains("5h") || lowerName.Contains("five hour")) kind = "5h";
                                QuotaWindow window = new QuotaWindow();
                                window.Key = bucketId;
                                window.Label = kind == "weekly" ? "周" : kind == "5h" ? "5 小时" : bucketName;
                                window.WindowKind = kind;
                                window.Group = groupName;
                                window.RemainingPercent = fraction.HasValue ? Math.Max(0, Math.Min(100, fraction.Value * 100)) : 0;
                                window.ResetAt = resetAt;
                                allWindows.Add(window);
                                string haystack = (groupName + " " + bucketName + " " + bucketId).ToLowerInvariant();
                                if (haystack.Contains("gemini") || haystack.Contains("argon")) geminiWindows.Add(window);
                            }
                        }
                    }
                    state.Windows = geminiWindows.Count > 0 ? geminiWindows : allWindows;
                    if (state.Windows.Count > 0)
                    {
                        return state;
                    }
                    return new GeminiState { Ok = false, Error = "Antigravity /usage 没有返回额度窗口" };
                }
            }

            string combined = (stdout ?? "") + "\n" + (stderr ?? "");
            string lower = combined.ToLowerInvariant();
            if (lower.Contains("authentication required") || lower.Contains("please visit the url to log in") || lower.Contains("waiting for authentication") || lower.Contains("not logged") || lower.Contains("login required"))
            {
                return new GeminiState { Ok = false, Error = "Antigravity 尚未登录或登录已过期。请在终端运行 agy 完成登录后再刷新。" };
            }
            string detail = Truncate((string.IsNullOrWhiteSpace(stderr) ? stdout : stderr), 220);
            return new GeminiState
            {
                Ok = false,
                Error = string.Format(CultureInfo.InvariantCulture, "Antigravity 额度查询失败（退出码 {0}）{1}", exitCode, string.IsNullOrEmpty(detail) ? "" : "：" + detail)
            };
        }

        // ── OpenCode Go ────────────────────────────────────────────────────

        private static string ReadOpenCodeKey()
        {
            string[] names = new string[] { "OPENCODE_API_KEY", "OPENCODE_GO_API_KEY" };
            foreach (string name in names)
            {
                string value = Environment.GetEnvironmentVariable(name);
                if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
            }
            foreach (string name in names)
            {
                string value = ReadUserEnvironment(name);
                if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
            }
            return null;
        }

        private OpenCodeState FetchOpenCode()
        {
            string key = ReadOpenCodeKey();
            if (string.IsNullOrEmpty(key))
            {
                return new OpenCodeState
                {
                    Ok = false,
                    Error = "未找到 OpenCode API Key。请设置用户环境变量 OPENCODE_API_KEY（或 OPENCODE_GO_API_KEY）后重启本程序。"
                };
            }
            Dictionary<string, string> headers = new Dictionary<string, string>();
            headers["Authorization"] = "Bearer " + key;
            headers["User-Agent"] = "Mozilla/5.0";
            string error;
            Dictionary<string, object> data = GetJson(OpenCodeUsageUrl, headers, true, out error);
            if (data == null)
            {
                return new OpenCodeState { Ok = false, Error = "读取 OpenCode 额度失败：" + error };
            }
            Dictionary<string, object> usage = AsDict(Get(data, "usage"));
            OpenCodeState state = new OpenCodeState();
            state.Ok = true;
            string[,] specs = new string[,]
            {
                { "rolling", "5 小时滚动", "5h" },
                { "weekly", "周", "weekly" },
                { "monthly", "月", "monthly" }
            };
            for (int i = 0; i < specs.GetLength(0); i++)
            {
                string keyName = specs[i, 0];
                string label = specs[i, 1];
                string kind = specs[i, 2];
                Dictionary<string, object> win = AsDict(Get(usage, keyName));
                if (win == null) continue;
                double? percent = AsDouble(Get(win, "percent"));
                if (!percent.HasValue) continue;
                double used = Math.Max(0, Math.Min(100, percent.Value));
                DateTimeOffset? resetAt = ParseDate(Get(win, "resetsAt"));
                if (!resetAt.HasValue) resetAt = ParseDate(Get(win, "resets_at"));
                state.Windows.Add(new QuotaWindow
                {
                    Key = "opencode-" + keyName,
                    Label = label,
                    WindowKind = kind,
                    RemainingPercent = Math.Max(0, Math.Min(100, 100 - used)),
                    UsedPercent = used,
                    HasUsedPercent = true,
                    ResetAt = resetAt
                });
            }
            if (state.Windows.Count == 0)
            {
                return new OpenCodeState { Ok = false, Error = "OpenCode Go 没有返回额度窗口" };
            }
            return state;
        }

        // ── Tibo ───────────────────────────────────────────────────────────

        private class ExtractedWindow
        {
            public string Label;
            public DateTimeOffset? StartAt;
            public DateTimeOffset? EndAt;
            public string TimeZone;
        }

        private static ExtractedWindow ExtractWindow(object raw)
        {
            object value = raw;
            object[] array = raw as object[];
            if (array != null && array.Length > 0) value = array[0];
            Dictionary<string, object> dict = AsDict(value);
            if (dict == null) return null;
            string label = Truncate(AsString(Get(dict, "label")) ?? AsString(Get(dict, "localized_label")) ?? AsString(Get(dict, "text")) ?? AsString(Get(dict, "name")) ?? "", 160);
            DateTimeOffset? start = ParseDate(Get(dict, "start_at"));
            if (!start.HasValue) start = ParseDate(Get(dict, "start"));
            if (!start.HasValue) start = ParseDate(Get(dict, "starts_at"));
            if (!start.HasValue) start = ParseDate(Get(dict, "from"));
            if (!start.HasValue) start = ParseDate(Get(dict, "startAt"));
            DateTimeOffset? end = ParseDate(Get(dict, "end_at"));
            if (!end.HasValue) end = ParseDate(Get(dict, "end"));
            if (!end.HasValue) end = ParseDate(Get(dict, "until"));
            if (!end.HasValue) end = ParseDate(Get(dict, "deadline_at"));
            if (!end.HasValue) end = ParseDate(Get(dict, "by"));
            if (!end.HasValue) end = ParseDate(Get(dict, "to"));
            if (!end.HasValue) end = ParseDate(Get(dict, "endAt"));
            string tz = AsString(Get(dict, "time_zone")) ?? AsString(Get(dict, "timezone")) ?? AsString(Get(dict, "tz"));
            if (string.IsNullOrEmpty(label) && !start.HasValue && !end.HasValue) return null;
            return new ExtractedWindow { Label = string.IsNullOrEmpty(label) ? null : label, StartAt = start, EndAt = end, TimeZone = tz };
        }

        private TiboState FetchTibo()
        {
            string forecastError;
            string feedError;
            Dictionary<string, object> forecast = GetJson(TiboForecastUrl, null, false, out forecastError);
            Dictionary<string, object> feed = GetJson(TiboFeedUrl, null, false, out feedError);
            if (forecast == null && feed == null)
            {
                return new TiboState { Ok = false, Error = "读取 Tibo 重置信号失败：" + (forecastError ?? feedError ?? "无响应") };
            }
            TiboState state = NormalizeTibo(forecast, feed);
            state.Ok = forecast != null || feed != null;
            state.Error = forecast == null ? "Tibo 主信号读取失败（仅显示帖子）：" + forecastError : null;
            state.FeedError = feedError;
            return state;
        }

        private TiboState NormalizeTibo(Dictionary<string, object> f, Dictionary<string, object> feed)
        {
            TiboState state = new TiboState();
            Dictionary<string, object> officialRaw = AsDict(Get(f, "official_signal"));
            ExtractedWindow officialWindow = null;
            if (officialRaw != null)
            {
                officialWindow = ExtractWindow(Get(officialRaw, "window"));
                if (officialWindow == null) officialWindow = ExtractWindow(officialRaw);
            }
            bool officialConfirmed = false;
            if (officialRaw != null)
            {
                officialConfirmed = AsBool(Get(officialRaw, "confirmed"))
                    || ParseDate(Get(officialRaw, "confirmed_at")).HasValue
                    || ParseDate(Get(officialRaw, "observed_at")).HasValue;
                string officialState = (AsString(Get(officialRaw, "status")) ?? AsString(Get(officialRaw, "state")) ?? "").ToLowerInvariant();
                if (officialState.Contains("confirm")) officialConfirmed = true;
            }
            ExtractedWindow teasedWindow = ExtractWindow(Get(f, "teased_window"));
            if (teasedWindow == null)
            {
                Dictionary<string, object> teaseSignal = AsDict(Get(f, "tease_signal"));
                teasedWindow = ExtractWindow(Get(teaseSignal, "window"));
            }
            Dictionary<string, object> teaseSignalDict = AsDict(Get(f, "tease_signal"));
            Dictionary<string, object> teasePost = AsDict(Get(teaseSignalDict, "post"));
            if (teasePost == null) teasePost = AsDict(Get(f, "latest_hint"));
            string teaseTier = AsString(Get(teaseSignalDict, "tier"));
            Dictionary<string, object> latestAlertDict = AsDict(Get(f, "latest_alert"));
            TiboAlert latestAlert = null;
            if (latestAlertDict != null)
            {
                latestAlert = new TiboAlert
                {
                    Id = AsString(Get(latestAlertDict, "id")) ?? "",
                    State = AsString(Get(latestAlertDict, "state")) ?? "",
                    At = ParseDate(Get(latestAlertDict, "source_at")) ?? ParseDate(Get(latestAlertDict, "at")),
                    Summary = Truncate(AsString(Get(latestAlertDict, "summary")) ?? "", 400),
                    Url = AsString(Get(latestAlertDict, "url"))
                };
            }

            DateTimeOffset? scheduledAt = null;
            if (officialWindow != null)
            {
                scheduledAt = officialWindow.EndAt ?? officialWindow.StartAt;
            }
            if (!scheduledAt.HasValue && teasedWindow != null) scheduledAt = teasedWindow.EndAt ?? teasedWindow.StartAt;
            DateTimeOffset? nextAt = null;
            if (scheduledAt.HasValue && scheduledAt.Value > DateTimeOffset.Now) nextAt = scheduledAt;

            string status = "idle";
            if (officialRaw != null) status = officialConfirmed ? "confirmed" : "announced";
            else if (teasedWindow != null || teasePost != null) status = "teased";

            List<TiboPost> feedPosts = new List<TiboPost>();
            if (feed != null)
            {
                object[] tweets = AsArray(Get(feed, "tweets"));
                if (tweets != null)
                {
                    foreach (object rawPost in tweets)
                    {
                        Dictionary<string, object> post = AsDict(rawPost);
                        if (post == null) continue;
                        string lane = AsString(Get(post, "tibo_lane")) ?? "";
                        string kind = AsString(Get(post, "kind")) ?? "";
                        bool explicitClaim = AsBool(Get(post, "explicit_reset_claim"));
                        feedPosts.Add(new TiboPost
                        {
                            Id = AsString(Get(post, "id")) ?? "",
                            At = ParseDate(Get(post, "at")) ?? ParseDate(Get(post, "declared_at")),
                            Url = AsString(Get(post, "url")),
                            Text = AsString(Get(post, "localized_text")) ?? AsString(Get(post, "text")) ?? "",
                            OriginalText = AsString(Get(post, "text")) ?? "",
                            IsReply = AsBool(Get(post, "is_reply")),
                            ResetRelated = lane == "reset_related" || explicitClaim || kind.IndexOf("reset", StringComparison.OrdinalIgnoreCase) >= 0
                        });
                    }
                }
                object[] context = AsArray(Get(feed, "radar_context"));
                if (context != null)
                {
                    foreach (object rawPost in context)
                    {
                        Dictionary<string, object> post = AsDict(rawPost);
                        if (post == null) continue;
                        string displayKind = AsString(Get(post, "display_kind")) ?? "";
                        feedPosts.Add(new TiboPost
                        {
                            Id = AsString(Get(post, "id")) ?? "",
                            At = ParseDate(Get(post, "at")),
                            Url = AsString(Get(post, "url")),
                            Text = AsString(Get(post, "localized_text")) ?? AsString(Get(post, "text")) ?? "",
                            OriginalText = AsString(Get(post, "text")) ?? "",
                            IsReply = false,
                            ResetRelated = displayKind.IndexOf("reset", StringComparison.OrdinalIgnoreCase) >= 0
                        });
                    }
                }
            }
            HashSet<string> seenIds = new HashSet<string>();
            List<TiboPost> posts = new List<TiboPost>();
            foreach (TiboPost post in feedPosts.OrderByDescending(p => p.At ?? DateTimeOffset.MinValue))
            {
                if (string.IsNullOrEmpty(post.Id) || seenIds.Contains(post.Id)) continue;
                seenIds.Add(post.Id);
                post.Text = Truncate(post.Text, 320);
                post.OriginalText = Truncate(post.OriginalText, 320);
                posts.Add(post);
                if (posts.Count >= 5) break;
            }
            state.Posts = posts;

            DateTimeOffset? lastResetAt = ParseDate(Get(f, "last_reset_at"));
            if (!lastResetAt.HasValue && feed != null)
            {
                object[] events = AsArray(Get(feed, "events"));
                if (events != null)
                {
                    List<DateTimeOffset> confirmedTimes = new List<DateTimeOffset>();
                    foreach (object rawEvent in events)
                    {
                        Dictionary<string, object> item = AsDict(rawEvent);
                        if (item == null) continue;
                        string group = AsString(Get(item, "group")) ?? "";
                        string announcement = AsString(Get(item, "announcement_state")) ?? "";
                        string observation = AsString(Get(item, "observation_result")) ?? "";
                        bool confirmed = announcement == "confirmed" || AsBool(Get(item, "confirmed")) || observation == "reset_observed";
                        if (group != "reset" || !confirmed) continue;
                        DateTimeOffset? time = ParseDate(Get(item, "effective_at")) ?? ParseDate(Get(item, "announced_at")) ?? ParseDate(Get(item, "date"));
                        if (time.HasValue) confirmedTimes.Add(time.Value);
                    }
                    if (confirmedTimes.Count > 0)
                    {
                        confirmedTimes.Sort();
                        lastResetAt = confirmedTimes[confirmedTimes.Count - 1];
                    }
                }
            }

            // probabilities: prefer the outlook when it has usable numbers
            Dictionary<string, object> outlook = AsDict(Get(f, "reset_outlook"));
            Dictionary<string, object> outlookProb = AsDict(Get(outlook, "probabilities"));
            Dictionary<string, object> baseProb = AsDict(Get(f, "probabilities"));
            Dictionary<string, object> chosenProb = null;
            bool useOutlook = false;
            if (outlookProb != null && (AsDouble(Get(outlookProb, "rounded_24h")).HasValue || AsDouble(Get(outlookProb, "rounded_48h")).HasValue))
            {
                chosenProb = outlookProb;
                useOutlook = true;
            }
            else
            {
                chosenProb = baseProb;
            }
            int? h24 = null;
            int? h48 = null;
            if (chosenProb != null)
            {
                double? p24 = AsDouble(Get(chosenProb, "rounded_24h"));
                double? p48 = AsDouble(Get(chosenProb, "rounded_48h"));
                if (p24.HasValue) h24 = (int?)Convert.ToInt32(p24.Value);
                if (p48.HasValue) h48 = (int?)Convert.ToInt32(p48.Value);
            }

            Dictionary<string, object> timeWindow = null;
            if (outlook != null) timeWindow = AsDict(Get(outlook, "time_window"));
            if (timeWindow == null) timeWindow = AsDict(Get(f, "time_window"));

            TiboOfficial official = null;
            if (officialRaw != null)
            {
                official = new TiboOfficial();
                official.Id = AsString(Get(officialRaw, "tweet_id")) ?? AsString(Get(officialRaw, "id")) ?? AsString(Get(officialRaw, "at")) ?? "";
                official.At = ParseDate(Get(officialRaw, "at")) ?? ParseDate(Get(officialRaw, "source_at")) ?? ParseDate(Get(officialRaw, "announced_at"));
                official.Summary = Truncate(AsString(Get(officialRaw, "summary")) ?? AsString(Get(officialRaw, "text")) ?? "", 400);
                official.Url = AsString(Get(officialRaw, "url"));
                official.Confirmed = officialConfirmed;
                if (officialWindow != null)
                {
                    official.WindowLabel = officialWindow.Label;
                    official.WindowStart = officialWindow.StartAt;
                    official.WindowEnd = officialWindow.EndAt;
                }
            }

            state.Status = status;
            state.Official = official;
            state.TeaseId = AsString(Get(teasePost, "id"));
            state.TeaseTier = teaseTier;
            state.TeaseQuote = Truncate(AsString(Get(teasePost, "quote")) ?? AsString(Get(teasePost, "text")) ?? "", 300);
            state.TeaseAt = ParseDate(Get(teasePost, "at")) ?? ParseDate(Get(teasePost, "declared_at"));
            state.TeaseUrl = AsString(Get(teasePost, "url"));
            state.LatestAlert = latestAlert;
            state.LastResetAt = lastResetAt;
            state.ScheduledResetAt = scheduledAt;
            state.NextResetAt = nextAt;
            state.H24 = h24;
            state.H48 = h48;
            state.ProbabilitySource = useOutlook ? "outlook" : "baseline";
            state.TimeWindowLabel = AsString(Get(timeWindow, "label"));
            state.TimeWindowTimezone = AsString(Get(timeWindow, "timezone")) ?? "UTC";
            state.Summary = official != null ? official.Summary : state.TeaseQuote;
            return state;
        }

        // ── alerts ─────────────────────────────────────────────────────────

        private string BuildAlertIdPrefix(string kind)
        {
            return kind;
        }

        private void AddAlert(List<AlertItem> output, string id, string kind, string priority, string title, string body)
        {
            if (alerted.Contains(id)) return;
            output.Add(new AlertItem { Id = id, Kind = kind, Priority = priority, Title = title, Body = body, At = DateTimeOffset.Now });
        }

        private List<AlertItem> BuildAlerts(AppSnapshot snapshot, DateTimeOffset now)
        {
            List<AlertItem> output = new List<AlertItem>();
            if (snapshot.ChatGpt != null && snapshot.ChatGpt.Ok && !snapshot.ChatGpt.Stale)
            {
                foreach (QuotaWindow window in snapshot.ChatGpt.Windows)
                {
                    string resetKey = window.ResetAt.HasValue ? window.ResetAt.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : "unknown";
                    if (window.RemainingPercent <= LowQuotaPercent)
                    {
                        string resetText = window.ResetAt.HasValue && window.ResetAt.Value > now ? "，" + FormatLocal(window.ResetAt) + " 重置" : "";
                        AddAlert(output,
                            "chatgpt:" + window.Key + ":low:" + resetKey,
                            "low",
                            window.RemainingPercent <= 0 ? "high" : "normal",
                            string.Format(CultureInfo.InvariantCulture, "ChatGPT {0}额度{1}", window.Label, window.RemainingPercent <= 0 ? "已用完" : "偏低"),
                            string.Format(CultureInfo.InvariantCulture, "剩余 {0}{1}。", FormatPercent(window.RemainingPercent), resetText));
                    }
                    if (window.ResetAt.HasValue && window.ResetAt.Value > now)
                    {
                        double minutes = Math.Ceiling((window.ResetAt.Value - now).TotalMinutes);
                        if (minutes <= PreResetMinutes)
                        {
                            AddAlert(output,
                                "chatgpt:" + window.Key + ":prereset:" + resetKey,
                                "prereset",
                                "normal",
                                string.Format(CultureInfo.InvariantCulture, "ChatGPT {0}额度即将重置", window.Label),
                                string.Format(CultureInfo.InvariantCulture, "将在 {0}（约 {1} 分钟后）重置，当前剩余 {2}%。", FormatLocal(window.ResetAt), minutes, FormatPercent(window.RemainingPercent)));
                        }
                    }
                }
                if (snapshot.ChatGpt.ResetCards != null)
                {
                    foreach (ResetCard card in snapshot.ChatGpt.ResetCards.Cards)
                    {
                        if (!card.ExpiresAt.HasValue) continue;
                        TimeSpan until = card.ExpiresAt.Value - now;
                        if (until.TotalSeconds <= 0 || until.TotalHours > CardExpiryHours) continue;
                        AddAlert(output,
                            "chatgpt:card:" + (string.IsNullOrEmpty(card.Id) ? card.ExpiresAt.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : card.Id),
                            "card",
                            "normal",
                            "ChatGPT 重置卡即将到期",
                            string.Format(CultureInfo.InvariantCulture, "{0} 将于 {1} 到期。", string.IsNullOrEmpty(card.Title) ? "重置卡" : card.Title, FormatLocal(card.ExpiresAt)));
                    }
                }
            }
            if (snapshot.OpenCode != null && snapshot.OpenCode.Ok && !snapshot.OpenCode.Stale)
            {
                foreach (QuotaWindow window in snapshot.OpenCode.Windows)
                {
                    string resetKey = window.ResetAt.HasValue ? window.ResetAt.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : "unknown";
                    if (window.RemainingPercent <= LowQuotaPercent)
                    {
                        string resetText = window.ResetAt.HasValue && window.ResetAt.Value > now ? "，" + FormatLocal(window.ResetAt) + " 重置" : "";
                        AddAlert(output,
                            "opencode:" + window.Key + ":low:" + resetKey,
                            "low",
                            window.RemainingPercent <= 0 ? "high" : "normal",
                            string.Format(CultureInfo.InvariantCulture, "OpenCode {0}额度{1}", window.Label, window.RemainingPercent <= 0 ? "已用完" : "偏低"),
                            string.Format(CultureInfo.InvariantCulture, "剩余 {0}{1}。", FormatPercent(window.RemainingPercent), resetText));
                    }
                    if (window.ResetAt.HasValue && window.ResetAt.Value > now)
                    {
                        double minutes = Math.Ceiling((window.ResetAt.Value - now).TotalMinutes);
                        if (minutes <= PreResetMinutes)
                        {
                            AddAlert(output,
                                "opencode:" + window.Key + ":prereset:" + resetKey,
                                "prereset",
                                "normal",
                                string.Format(CultureInfo.InvariantCulture, "OpenCode {0}额度即将重置", window.Label),
                                string.Format(CultureInfo.InvariantCulture, "将在 {0}（约 {1} 分钟后）重置，当前剩余 {2}%。", FormatLocal(window.ResetAt), minutes, FormatPercent(window.RemainingPercent)));
                        }
                    }
                }
            }
            if (snapshot.Gemini != null && snapshot.Gemini.Ok && !snapshot.Gemini.Stale)
            {
                foreach (QuotaWindow window in snapshot.Gemini.Windows)
                {
                    string resetKey = window.ResetAt.HasValue ? window.ResetAt.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : "unknown";
                    if (window.RemainingPercent <= LowQuotaPercent)
                    {
                        string resetText = window.ResetAt.HasValue && window.ResetAt.Value > now ? "，" + FormatLocal(window.ResetAt) + " 重置" : "";
                        AddAlert(output,
                            "gemini:" + window.Key + ":low:" + resetKey,
                            "low",
                            window.RemainingPercent <= 0 ? "high" : "normal",
                            string.Format(CultureInfo.InvariantCulture, "Gemini {0}额度{1}", window.Label, window.RemainingPercent <= 0 ? "已用完" : "偏低"),
                            string.Format(CultureInfo.InvariantCulture, "剩余 {0}{1}。", FormatPercent(window.RemainingPercent), resetText));
                    }
                    if (window.ResetAt.HasValue && window.ResetAt.Value > now)
                    {
                        double minutes = Math.Ceiling((window.ResetAt.Value - now).TotalMinutes);
                        if (minutes <= PreResetMinutes)
                        {
                            AddAlert(output,
                                "gemini:" + window.Key + ":prereset:" + resetKey,
                                "prereset",
                                "normal",
                                string.Format(CultureInfo.InvariantCulture, "Gemini {0}额度即将重置", window.Label),
                                string.Format(CultureInfo.InvariantCulture, "将在 {0}（约 {1} 分钟后）重置。", FormatLocal(window.ResetAt), minutes));
                        }
                    }
                }
            }
            if (snapshot.Tibo != null && snapshot.Tibo.Ok && !snapshot.Tibo.Stale)
            {
                TiboState tibo = snapshot.Tibo;
                if (tibo.Official != null)
                {
                    string id = !string.IsNullOrEmpty(tibo.Official.Id) ? tibo.Official.Id : (tibo.Official.At.HasValue ? tibo.Official.At.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : "official");
                    string windowKey = (tibo.Official.WindowStart.HasValue ? tibo.Official.WindowStart.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : "") + "|" + (tibo.Official.WindowEnd.HasValue ? tibo.Official.WindowEnd.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : "");
                    if (tibo.Official.Confirmed)
                    {
                        AddAlert(output,
                            "tibo:confirmed:" + id + ":" + windowKey,
                            "tibo-confirmed",
                            "high",
                            "Tibo 确认重置已生效",
                            "Tibo 已确认本次 ChatGPT / Codex 额度重置" + (string.IsNullOrEmpty(tibo.Official.Summary) ? "。" : "：" + Truncate(tibo.Official.Summary, 120) + "。"));
                    }
                    else
                    {
                        string when = tibo.ScheduledResetAt.HasValue ? FormatLocal(tibo.ScheduledResetAt) + "（本地时间）" : "时间待定";
                        AddAlert(output,
                            "tibo:announced:" + id + ":" + windowKey,
                            "tibo-announcement",
                            "high",
                            "Tibo 宣布重置",
                            "Tibo 已宣布下一次 ChatGPT / Codex 重置：" + when + "。");
                    }
                    if (tibo.NextResetAt.HasValue && tibo.NextResetAt.Value > now)
                    {
                        double minutes = Math.Ceiling((tibo.NextResetAt.Value - now).TotalMinutes);
                        if (minutes <= PreResetMinutes)
                        {
                            AddAlert(output,
                                "tibo:prereset:" + id + ":" + tibo.NextResetAt.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                                "prereset",
                                "normal",
                                "Tibo 公布的重置时间即将到达",
                                "公告窗口 " + FormatLocal(tibo.NextResetAt) + " 即将到达，等待 Tibo 确认。");
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(tibo.TeaseQuote))
                {
                    string id = !string.IsNullOrEmpty(tibo.TeaseId) ? tibo.TeaseId : (tibo.TeaseAt.HasValue ? tibo.TeaseAt.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : "tease");
                    AddAlert(output,
                        "tibo:tease:" + id,
                        "tibo-tease",
                        "low",
                        "Tibo 释放重置暗示",
                        Truncate(tibo.TeaseQuote, 140));
                }
                if (tibo.Official == null && string.IsNullOrEmpty(tibo.TeaseQuote) && tibo.LatestAlert != null && tibo.LatestAlert.State == "confirmed" && tibo.LatestAlert.At.HasValue)
                {
                    long age = ToUnixMs(now) - ToUnixMs(tibo.LatestAlert.At.Value);
                    if (age <= RecentTiboAlertMs)
                    {
                        AddAlert(output,
                            "tibo:recent:" + (string.IsNullOrEmpty(tibo.LatestAlert.Id) ? tibo.LatestAlert.At.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) : tibo.LatestAlert.Id),
                            "tibo-confirmed",
                            "high",
                            "Tibo 重置已确认",
                            string.IsNullOrEmpty(tibo.LatestAlert.Summary) ? "Tibo 已确认重置。" : tibo.LatestAlert.Summary);
                    }
                }
            }
            return output;
        }

        // ── refresh ────────────────────────────────────────────────────────

        public RefreshResult Refresh()
        {
            DateTimeOffset now = DateTimeOffset.Now;
            RefreshResult result = new RefreshResult();
            ChatGptState chatgpt = null;
            OpenCodeState opencode = null;
            GeminiState gemini = null;
            TiboState tibo = null;
            try { chatgpt = FetchChatGpt(); } catch (Exception ex) { chatgpt = new ChatGptState { Ok = false, Error = ex.Message }; }
            try { opencode = FetchOpenCode(); } catch (Exception ex) { opencode = new OpenCodeState { Ok = false, Error = ex.Message }; }
            try { gemini = FetchGemini(); } catch (Exception ex) { gemini = new GeminiState { Ok = false, Error = ex.Message }; }
            try { tibo = FetchTibo(); } catch (Exception ex) { tibo = new TiboState { Ok = false, Error = ex.Message }; }

            if (chatgpt == null || !chatgpt.Ok)
            {
                if (lastChatGpt != null && lastChatGpt.Ok)
                {
                    lastChatGpt.Stale = true;
                    lastChatGpt.Error = chatgpt != null ? chatgpt.Error : "读取失败";
                    chatgpt = lastChatGpt;
                }
            }
            else
            {
                lastChatGpt = chatgpt;
            }
            if (opencode == null || !opencode.Ok)
            {
                if (lastOpenCode != null && lastOpenCode.Ok)
                {
                    lastOpenCode.Stale = true;
                    lastOpenCode.Error = opencode != null ? opencode.Error : "读取失败";
                    opencode = lastOpenCode;
                }
            }
            else
            {
                lastOpenCode = opencode;
            }
            if (gemini == null || !gemini.Ok)
            {
                if (lastGemini != null && lastGemini.Ok)
                {
                    lastGemini.Stale = true;
                    lastGemini.Error = gemini != null ? gemini.Error : "读取失败";
                    gemini = lastGemini;
                }
            }
            else
            {
                lastGemini = gemini;
            }
            if (tibo == null || !tibo.Ok)
            {
                if (lastTibo != null && lastTibo.Ok)
                {
                    lastTibo.Stale = true;
                    lastTibo.Error = tibo != null ? tibo.Error : "读取失败";
                    tibo = lastTibo;
                }
            }
            else
            {
                lastTibo = tibo;
            }

            AppSnapshot snapshot = new AppSnapshot();
            snapshot.ChatGpt = chatgpt;
            snapshot.OpenCode = opencode;
            snapshot.Gemini = gemini;
            snapshot.Tibo = tibo;
            snapshot.UpdatedAt = now;
            snapshot.Loading = false;
            List<AlertItem> newAlerts = BuildAlerts(snapshot, now);
            foreach (AlertItem item in newAlerts)
            {
                alerted.Add(item.Id);
                alertList.Add(item);
            }
            if (alertList.Count > 20)
            {
                alertList.RemoveRange(0, alertList.Count - 20);
            }
            if (newAlerts.Count > 0) SaveState();
            snapshot.Alerts = alertList.Skip(Math.Max(0, alertList.Count - 10)).ToList();
            result.Snapshot = snapshot;
            result.NewAlerts = newAlerts;
            Log(string.Format(CultureInfo.InvariantCulture, "refreshed: chatgpt={0} opencode={1} gemini={2} tibo={3} newAlerts={4}", chatgpt != null && chatgpt.Ok, opencode != null && opencode.Ok, gemini != null && gemini.Ok, tibo != null && tibo.Ok, newAlerts.Count));
            return result;
        }
    }
}
