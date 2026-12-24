// Локальный HTTP API для LightBar: слушает только 127.0.0.1, каждый запрос требует ключ.
// Ключи хранятся как SHA-256, сам ключ показывается один раз при создании.
// C# 5.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace LightBar
{
    public class ApiKeyData
    {
        public string Name;
        public string Hash;      // sha256(ключ), hex
        public string Prefix;    // начало ключа, чтобы узнать его в списке
        public string Created;
    }

    public static class ApiKeys
    {
        public static string Generate(out string hash, out string prefix)
        {
            byte[] b = new byte[24];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            string key = "lb_" + Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            hash = Hash(key);
            prefix = key.Substring(0, 9);
            return key;
        }

        public static string Hash(string key)
        {
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-", "").ToLowerInvariant();
        }

        // сравнение за постоянное время
        public static bool FixedEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }

    public class ApiResult
    {
        public int Code;
        public object Body;
        public ApiResult(int code, object body) { Code = code; Body = body; }

        public static ApiResult Ok(object body) { return new ApiResult(200, body); }
        public static ApiResult Error(int code, string message)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["error"] = message;
            return new ApiResult(code, d);
        }
    }

    /// <summary>Обработчик запроса после проверки ключа: метод, путь (без query), JSON-тело.</summary>
    public delegate ApiResult ApiHandlerFunc(string method, string path, Dictionary<string, object> body);

    public class ApiServer
    {
        const int MaxHeader = 16 * 1024, MaxBody = 64 * 1024;

        readonly ApiHandlerFunc handler;
        TcpListener listener;
        Thread thread;
        volatile bool running;
        volatile string[] keyHashes = new string[0];

        public int Port { get; private set; }
        public bool Running { get { return running; } }
        public string LastError = "";

        public ApiServer(ApiHandlerFunc handler) { this.handler = handler; }

        public void SetKeys(IEnumerable<ApiKeyData> keys)
        {
            List<string> h = new List<string>();
            if (keys != null) foreach (ApiKeyData k in keys) if (!string.IsNullOrEmpty(k.Hash)) h.Add(k.Hash);
            keyHashes = h.ToArray();
        }

        public bool Start(int port)
        {
            Stop();
            try
            {
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                Port = port;
                running = true;
                LastError = "";
                thread = new Thread(AcceptLoop) { IsBackground = true, Name = "LightBar API" };
                thread.Start();
                return true;
            }
            catch (Exception ex)
            {
                SocketException se = ex as SocketException;
                LastError = se != null && se.SocketErrorCode == SocketError.AddressAlreadyInUse
                    ? string.Format(L.T("порт {0} уже занят: его слушает другая программа или копия LightBar другого пользователя Windows", "port {0} is already in use: another program or another Windows user's LightBar is listening on it"), port)
                    : ex.Message;
                running = false;
                listener = null;
                return false;
            }
        }

        public void Stop()
        {
            running = false;
            if (listener != null) { try { listener.Stop(); } catch { } listener = null; }
        }

        void AcceptLoop()
        {
            TcpListener l = listener;
            while (running && l != null)
            {
                TcpClient c;
                try { c = l.AcceptTcpClient(); }
                catch { if (!running) return; continue; }
                ThreadPool.QueueUserWorkItem(HandleClient, c);
            }
        }

        void HandleClient(object state)
        {
            using (TcpClient client = (TcpClient)state)
            {
                try
                {
                    client.ReceiveTimeout = 5000;
                    client.SendTimeout = 5000;
                    NetworkStream ns = client.GetStream();
                    ApiResult res = Process(ns);
                    Write(ns, res);
                }
                catch { /* клиент отвалился */ }
            }
        }

        ApiResult Process(NetworkStream ns)
        {
            // ---- заголовки ----
            MemoryStream buf = new MemoryStream();
            byte[] chunk = new byte[4096];
            int headerEnd = -1;
            while (headerEnd < 0)
            {
                int n = ns.Read(chunk, 0, chunk.Length);
                if (n <= 0) return ApiResult.Error(400, "incomplete request");
                buf.Write(chunk, 0, n);
                headerEnd = IndexOf(buf.GetBuffer(), (int)buf.Length, new byte[] { 13, 10, 13, 10 });
                if (headerEnd < 0 && buf.Length > MaxHeader) return ApiResult.Error(431, "headers too large");
            }
            byte[] all = buf.ToArray();
            string head = Encoding.ASCII.GetString(all, 0, headerEnd);
            string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] rl = lines[0].Split(' ');
            if (rl.Length < 3) return ApiResult.Error(400, "bad request line");
            string method = rl[0].ToUpperInvariant();
            string path = rl[1];
            int q = path.IndexOf('?');
            string query = q >= 0 ? path.Substring(q + 1) : "";
            if (q >= 0) path = path.Substring(0, q);
            path = path.TrimEnd('/');
            if (path == "") path = "/";

            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                int c = lines[i].IndexOf(':');
                if (c > 0) headers[lines[i].Substring(0, c).Trim()] = lines[i].Substring(c + 1).Trim();
            }

            // ---- защита от сайтов в браузере (DNS rebinding): Host только локальный ----
            string host;
            headers.TryGetValue("Host", out host);
            if (!IsLocalHost(host)) return ApiResult.Error(403, "host not allowed");

            // ---- тело ----
            int len = 0;
            string cl;
            if (headers.TryGetValue("Content-Length", out cl) && !int.TryParse(cl, out len)) return ApiResult.Error(400, "bad content-length");
            if (len < 0 || len > MaxBody) return ApiResult.Error(413, "body too large");
            byte[] body = new byte[len];
            int have = Math.Min(len, all.Length - (headerEnd + 4));
            Array.Copy(all, headerEnd + 4, body, 0, have);
            while (have < len)
            {
                int n = ns.Read(body, have, len - have);
                if (n <= 0) return ApiResult.Error(400, "incomplete body");
                have += n;
            }

            // ---- маршруты без ключа ----
            if (path == "/api/health" && method == "GET")
            {
                Dictionary<string, object> h = new Dictionary<string, object>();
                h["ok"] = true;
                return ApiResult.Ok(h);
            }
            if (method == "OPTIONS") return ApiResult.Error(405, "CORS is not supported");

            // ---- ключ ----
            string key = null, auth;
            if (headers.TryGetValue("Authorization", out auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                key = auth.Substring(7).Trim();
            else if (headers.TryGetValue("X-Api-Key", out auth))
                key = auth.Trim();
            string[] hashes = keyHashes;
            if (hashes.Length == 0) return ApiResult.Error(401, "no API keys configured: create one in LightBar → API → Keys");
            if (string.IsNullOrEmpty(key)) return ApiResult.Error(401, "API key required (Authorization: Bearer <key> or X-Api-Key)");
            string kh = ApiKeys.Hash(key);
            bool ok = false;
            foreach (string h in hashes) ok |= ApiKeys.FixedEquals(h, kh);
            if (!ok) return ApiResult.Error(401, "invalid API key");

            // ---- JSON ----
            Dictionary<string, object> json = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (len > 0)
            {
                try
                {
                    object parsed = new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(body));
                    Dictionary<string, object> d = parsed as Dictionary<string, object>;
                    if (d == null) return ApiResult.Error(400, "JSON body must be an object");
                    foreach (KeyValuePair<string, object> kv in d) json[kv.Key] = kv.Value;
                }
                catch (Exception ex) { return ApiResult.Error(400, "invalid JSON: " + ex.Message); }
            }
            // параметры из адреса (?lamp=…) — для GET, где тела нет; поле из JSON важнее
            foreach (string pair in query.Split('&'))
            {
                if (pair == "") continue;
                int eq = pair.IndexOf('=');
                string k, v;
                try
                {
                    k = Uri.UnescapeDataString((eq < 0 ? pair : pair.Substring(0, eq)).Replace('+', ' '));
                    v = eq < 0 ? "" : Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
                }
                catch (Exception) { return ApiResult.Error(400, "bad query string"); }
                if (k != "" && !json.ContainsKey(k)) json[k] = v;
            }

            try { return handler(method, path, json) ?? ApiResult.Error(500, "no result"); }
            catch (Exception ex) { return ApiResult.Error(500, ex.Message); }
        }

        bool IsLocalHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            host = host.Trim().ToLowerInvariant();
            string p = ":" + Port;
            return host == "127.0.0.1" || host == "localhost" || host == "127.0.0.1" + p || host == "localhost" + p;
        }

        static int IndexOf(byte[] data, int length, byte[] pattern)
        {
            for (int i = 0; i + pattern.Length <= length; i++)
            {
                int j = 0;
                while (j < pattern.Length && data[i + j] == pattern[j]) j++;
                if (j == pattern.Length) return i;
            }
            return -1;
        }

        static void Write(NetworkStream ns, ApiResult res)
        {
            byte[] body = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(res.Body));
            string head = string.Format(
                "HTTP/1.1 {0} {1}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {2}\r\n" +
                "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n",
                res.Code, Reason(res.Code), body.Length);
            byte[] h = Encoding.ASCII.GetBytes(head);
            ns.Write(h, 0, h.Length);
            ns.Write(body, 0, body.Length);
            ns.Flush();
        }

        static string Reason(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 413: return "Payload Too Large";
                case 431: return "Request Header Fields Too Large";
                case 503: return "Service Unavailable";
                default: return "Error";
            }
        }
    }
}
