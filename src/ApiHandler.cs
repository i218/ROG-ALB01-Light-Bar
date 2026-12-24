// Команды HTTP API. Выполняются в потоке окна (через Control.Invoke), поэтому
// не пересекаются с действиями из окна, трея и автоматики. C# 5.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Forms;

namespace LightBar
{
    class ApiBadRequest : Exception
    {
        public ApiBadRequest(string message) : base(message) { }
    }

    public class ApiHandler
    {
        readonly LampController lamp;
        readonly Control ui;

        static readonly string[] Endpoints = {
            "GET  /api/health                       no key needed",
            "GET  /api/status",
            "POST /api/white   {brightness, kelvin | cold, warm, fade}",
            "POST /api/rgb     {effect, color:'#rrggbb' | r,g,b, fade}",
            "POST /api/state   {brightness, kelvin, effect, color, fade}",
            "POST /api/on      {fade}",
            "POST /api/off     {fade}",
            "POST /api/toggle  {fade}",
            "GET  /api/presets",
            "POST /api/preset  {name, fade}",
            "GET  /api/lamps                        connected lamps",
            "any request: lamp = 'all' or a serial number (without it: the lamps selected in the window)",
        };

        public ApiHandler(LampController lamp, Control ui)
        {
            this.lamp = lamp;
            this.ui = ui;
        }

        /// <summary>Вызывается из потока сервера.</summary>
        public ApiResult Handle(string method, string path, Dictionary<string, object> body)
        {
            ApiResult res = null;
            try
            {
                if (ui.IsDisposed || !ui.IsHandleCreated) return ApiResult.Error(503, "application is shutting down");
                ui.Invoke((MethodInvoker)delegate { res = Route(method, path, body); });
            }
            catch (ObjectDisposedException) { return ApiResult.Error(503, "application is shutting down"); }
            catch (InvalidOperationException) { return ApiResult.Error(503, "application is shutting down"); }
            return res;
        }

        ApiResult Route(string method, string path, Dictionary<string, object> body)
        {
            try
            {
                // какими лампами: поле lamp ("all" — все, иначе серийный номер); без него — как в окне
                string want = GetString(body, "lamp"), sel = null;
                if (want != null)
                {
                    want = want.Trim();
                    if (want == "" || string.Equals(want, "all", StringComparison.OrdinalIgnoreCase)) sel = "";
                    else if (lamp.Inactive) return Unavailable();
                    else if (!lamp.HasLamp(want)) return ApiResult.Error(404, "lamp not connected: " + want + ", see GET /api/lamps");
                    else sel = want;
                }
                return lamp.WithTarget(sel, () => Dispatch(method, path, body));
            }
            catch (ApiBadRequest ex) { return ApiResult.Error(400, ex.Message); }
        }

        ApiResult Dispatch(string method, string path, Dictionary<string, object> body)
        {
            {
                switch (path)
                {
                    case "/":
                    case "/api":
                        if (method != "GET") return MethodNotAllowed();
                        Dictionary<string, object> idx = new Dictionary<string, object>();
                        idx["endpoints"] = Endpoints;
                        return ApiResult.Ok(idx);

                    case "/api/status":
                        if (method != "GET") return MethodNotAllowed();
                        return StatusResult();

                    case "/api/lamps":
                        if (method != "GET") return MethodNotAllowed();
                        return LampsResult();

                    case "/api/presets":
                        if (method != "GET") return MethodNotAllowed();
                        List<object> list = new List<object>();
                        foreach (PresetData p in lamp.Settings.Presets) list.Add(PresetToJson(p));
                        Dictionary<string, object> pr = new Dictionary<string, object>();
                        pr["presets"] = list;
                        return ApiResult.Ok(pr);

                    case "/api/preset":
                        if (method != "POST") return MethodNotAllowed();
                        return ApplyPreset(body);

                    case "/api/on":
                        if (method != "POST") return MethodNotAllowed();
                        return Done(lamp.TurnOn(GetFade(body)));

                    case "/api/off":
                        if (method != "POST") return MethodNotAllowed();
                        return Done(lamp.TurnOff(GetFade(body)));

                    case "/api/toggle":
                        if (method != "POST") return MethodNotAllowed();
                        LightState cur = lamp.ReadState();
                        if (cur == null) return Unavailable();
                        return Done(cur.IsDark ? lamp.TurnOn(GetFade(body)) : lamp.TurnOff(GetFade(body)));

                    case "/api/white":
                        if (method != "POST") return MethodNotAllowed();
                        return ApplyPartial(body, true, false);

                    case "/api/rgb":
                        if (method != "POST") return MethodNotAllowed();
                        return ApplyPartial(body, false, true);

                    case "/api/state":
                        if (method != "POST") return MethodNotAllowed();
                        return ApplyPartial(body, true, true);

                    default:
                        return ApiResult.Error(404, "unknown endpoint, see GET /api");
                }
            }
        }

        // ---------------- команды ----------------
        ApiResult ApplyPartial(Dictionary<string, object> body, bool allowWhite, bool allowRgb)
        {
            LightState cur = lamp.ReadState();
            if (cur == null) return Unavailable();
            LightState t = cur.Clone();
            bool changed = false;

            if (allowWhite)
            {
                int br, k;
                LightBarDevice.ChannelsToWhite(cur.Cold, cur.Warm, out br, out k);
                bool any = false;
                int v;
                if (TryInt(body, "brightness", 0, 100, out v)) { br = v; any = true; }
                if (TryInt(body, "kelvin", LightBarDevice.MinKelvin, LightBarDevice.MaxKelvin, out v)) { k = v; any = true; }
                if (any) LightBarDevice.WhiteToChannels(br, k, out t.Cold, out t.Warm);

                int cold, warm;
                bool hasCold = TryInt(body, "cold", 0, 255, out cold), hasWarm = TryInt(body, "warm", 0, 255, out warm);
                if (hasCold || hasWarm)
                {
                    if (any) throw new ApiBadRequest("use either brightness/kelvin or cold/warm");
                    if (hasCold) t.Cold = (byte)cold;
                    if (hasWarm) t.Warm = (byte)warm;
                    if (t.Cold + t.Warm > LightBarDevice.MaxWhiteSum)
                        throw new ApiBadRequest(string.Format("cold + warm must be <= {0}", LightBarDevice.MaxWhiteSum));
                    any = true;
                }
                changed |= any;
            }

            if (allowRgb)
            {
                string fxName = GetString(body, "effect");
                byte r, g, b;
                bool hasColor = TryColor(body, out r, out g, out b);
                if (fxName != null)
                {
                    t.Effect = ParseEffect(fxName);
                    changed = true;
                }
                else if (hasColor && !HasColor(t.Effect)) t.Effect = RgbEffect.Static;

                if (hasColor) { t.R = r; t.G = g; t.B = b; changed = true; }
                else if (HasColor(t.Effect) && t.R == 0 && t.G == 0 && t.B == 0 && fxName != null && t.Effect != RgbEffect.Off)
                {
                    t.R = 255; t.G = 255; t.B = 255;   // эффект с цветом, а цвет не задан и не было — белый
                }
                if (!HasColor(t.Effect)) { t.R = 0; t.G = 0; t.B = 0; }
            }

            if (!changed) throw new ApiBadRequest("nothing to change");
            if (!lamp.ApplyState(t, GetFade(body))) return Unavailable();
            return StatusResult();
        }

        ApiResult ApplyPreset(Dictionary<string, object> body)
        {
            string name = GetString(body, "name");
            if (string.IsNullOrEmpty(name)) throw new ApiBadRequest("name is required");
            PresetData found = lamp.Settings.Presets.Find(delegate(PresetData p) { return string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase); });
            if (found == null) return ApiResult.Error(404, "preset not found: " + name);
            if (!lamp.ApplyState(found.ToState(), GetFade(body))) return Unavailable();
            return StatusResult();
        }

        ApiResult Done(bool ok) { return ok ? StatusResult() : Unavailable(); }

        /// <summary>Состояние главной лампы (первой из целевых). target — "all" или серийный номер,
        /// lamps — сколько ламп подключено.</summary>
        ApiResult StatusResult()
        {
            Dictionary<string, object> s = new Dictionary<string, object>();
            s["connected"] = lamp.Connected;
            s["autoOff"] = lamp.IsAutoOff;
            s["fadeMs"] = lamp.DefaultFade;
            s["target"] = TargetName();
            s["lamps"] = lamp.Lamps.Count;
            if (!lamp.Connected) { s["status"] = lamp.Status; return ApiResult.Ok(s); }

            s["device"] = DeviceJson(lamp.Device);
            LightState st = lamp.ReadState();
            if (st == null) { s["connected"] = false; s["status"] = lamp.Status; return ApiResult.Ok(s); }
            AddLight(s, st);
            return ApiResult.Ok(s);
        }

        /// <summary>Все подключённые лампы, у каждой — её свет; target — куда идут команды без поля lamp.</summary>
        ApiResult LampsResult()
        {
            Dictionary<string, object> res = new Dictionary<string, object>();
            res["target"] = TargetName();
            List<object> list = new List<object>();
            if (!lamp.Inactive && lamp.Lamps.Count == 0) lamp.Connect();
            foreach (LightBarDevice d in lamp.Lamps)
            {
                Dictionary<string, object> j = DeviceJson(d);
                string sn = d.Serial;
                LightState st = lamp.WithTarget(sn, () => lamp.ReadState());
                j["connected"] = st != null;
                if (st != null) AddLight(j, st);
                list.Add(j);
            }
            res["lamps"] = list;
            if (list.Count == 0) res["status"] = lamp.Status;
            return ApiResult.Ok(res);
        }

        string TargetName() { return lamp.TargetSerial == "" ? "all" : lamp.TargetSerial; }

        static Dictionary<string, object> DeviceJson(LightBarDevice d)
        {
            Dictionary<string, object> dev = new Dictionary<string, object>();
            dev["serial"] = d.Serial;
            dev["model"] = d.Info.ModelName;
            dev["product"] = d.Info.ProductName;
            dev["firmware"] = d.Info.FirmwareVersion;
            return dev;
        }

        static void AddLight(Dictionary<string, object> s, LightState st)
        {
            int br, k;
            LightBarDevice.ChannelsToWhite(st.Cold, st.Warm, out br, out k);
            s["on"] = !st.IsDark;

            Dictionary<string, object> w = new Dictionary<string, object>();
            w["brightness"] = br;
            w["kelvin"] = br > 0 ? (object)k : null;
            w["cold"] = (int)st.Cold;
            w["warm"] = (int)st.Warm;
            s["white"] = w;

            Dictionary<string, object> rgb = new Dictionary<string, object>();
            bool darkStatic = st.Effect == RgbEffect.Static && st.R == 0 && st.G == 0 && st.B == 0;
            rgb["effect"] = darkStatic ? "off" : EffectName(st.Effect);
            rgb["r"] = (int)st.R; rgb["g"] = (int)st.G; rgb["b"] = (int)st.B;
            rgb["color"] = string.Format("#{0:x2}{1:x2}{2:x2}", st.R, st.G, st.B);
            s["rgb"] = rgb;
        }

        ApiResult Unavailable() { return ApiResult.Error(503, "lamp unavailable: " + lamp.Status); }
        static ApiResult MethodNotAllowed() { return ApiResult.Error(405, "method not allowed"); }

        static Dictionary<string, object> PresetToJson(PresetData p)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["name"] = p.Name;
            d["brightness"] = p.Brightness;
            d["kelvin"] = p.Kelvin;
            d["effect"] = EffectName(p.GetEffect());
            d["color"] = string.Format("#{0:x2}{1:x2}{2:x2}", p.R, p.G, p.B);
            return d;
        }

        // ---------------- разбор параметров ----------------
        int GetFade(Dictionary<string, object> body)
        {
            int v;
            return TryInt(body, "fade", 0, 10000, out v) ? v : lamp.DefaultFade;
        }

        static bool HasColor(RgbEffect fx)
        {
            return fx == RgbEffect.Static || fx == RgbEffect.Breath || fx == RgbEffect.Strobe;
        }

        static string EffectName(RgbEffect fx) { return fx.ToString().ToLowerInvariant(); }

        static RgbEffect ParseEffect(string s)
        {
            switch (s.Trim().ToLowerInvariant())
            {
                case "off": case "dark": case "none": return RgbEffect.Off;
                case "static": return RgbEffect.Static;
                case "breath": case "breathing": return RgbEffect.Breath;
                case "strobe": case "strobing": return RgbEffect.Strobe;
                case "cycle": return RgbEffect.Cycle;
                case "rainbow": return RgbEffect.Rainbow;
                default: throw new ApiBadRequest("effect must be one of: off, static, breath, strobe, cycle, rainbow");
            }
        }

        static string GetString(Dictionary<string, object> body, string name)
        {
            object o;
            if (!body.TryGetValue(name, out o) || o == null) return null;
            string s = o as string;
            if (s == null) throw new ApiBadRequest(name + " must be a string");
            return s;
        }

        static bool TryInt(Dictionary<string, object> body, string name, int min, int max, out int value)
        {
            value = 0;
            object o;
            if (!body.TryGetValue(name, out o) || o == null) return false;
            double d;
            try
            {
                if (o is string) d = double.Parse((string)o, CultureInfo.InvariantCulture);
                else d = Convert.ToDouble(o, CultureInfo.InvariantCulture);
            }
            catch { throw new ApiBadRequest(name + " must be a number"); }
            if (double.IsNaN(d) || d < min || d > max) throw new ApiBadRequest(string.Format("{0} must be in {1}..{2}", name, min, max));
            value = (int)Math.Round(d);
            return true;
        }

        static bool TryColor(Dictionary<string, object> body, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            string hex = GetString(body, "color");
            if (hex != null)
            {
                hex = hex.Trim().TrimStart('#');
                int v;
                if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v))
                    throw new ApiBadRequest("color must look like #rrggbb");
                r = (byte)(v >> 16); g = (byte)(v >> 8); b = (byte)v;
                return true;
            }
            int ri, gi, bi;
            bool hr = TryInt(body, "r", 0, 255, out ri), hg = TryInt(body, "g", 0, 255, out gi), hb = TryInt(body, "b", 0, 255, out bi);
            if (!hr && !hg && !hb) return false;
            if (!(hr && hg && hb)) throw new ApiBadRequest("give all of r, g, b (or color)");
            r = (byte)ri; g = (byte)gi; b = (byte)bi;
            return true;
        }
    }
}
