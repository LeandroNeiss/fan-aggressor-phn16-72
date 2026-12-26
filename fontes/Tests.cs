using System;
using System.Collections.Generic;

namespace FanAggressor {
    public static class Tests {
        sealed class Fake : IHardware {
            public List<string> Calls = new List<string>(); public bool FailWrite, FailAuto;
            public Reading Read() { return R(60); }
            public void Auto() { Calls.Add("auto"); if(FailAuto) throw new Exception("auto failed"); }
            public void Max() { Calls.Add("max"); if(FailWrite) throw new Exception("write failed"); }
            public void Manual(int c,int g) { Calls.Add("manual:"+c+":"+g); if(FailWrite) throw new Exception("write failed"); }
            public void Dispose() {}
            public int Profile = Profiles.Balanced;
            public ProfileInfo GetProfile() { return new ProfileInfo { Current = Profile, SupportedMask = 0x73 }; }
            public void SetProfile(int v) { Calls.Add("profile:" + v); Profile = v; }
        }
        static Reading R(int c, int g = 50) { return new Reading { CpuTemp = c, GpuTemp = g, CpuRpm = 3000, GpuRpm = 2250, CpuMode = 1, GpuMode = 1 }; }
        static void Check(bool value, string name) { if(!value) throw new Exception("FAILED: " + name); }
        static void Throws(Action a, string name) { bool threw = false; try { a(); } catch { threw = true; } Check(threw, name); }
        public static string Run() {
            var report = new List<string>();
            Action<string, Action> test = (name, action) => { action(); report.Add("PASS: " + name); };
            test("WMI packets for auto / max / custom and independent fans", delegate {
                Check(AcerHardware.ModePacket(1)==0x410009 && AcerHardware.ModePacket(2)==0x820009 && AcerHardware.ModePacket(3)==0xc30009,"modes");
                Check(AcerHardware.SpeedPacket(1,60)==0x3c01 && AcerHardware.SpeedPacket(4,75)==0x4b04,"speeds");
                Throws(()=>AcerHardware.SpeedPacket(1,0),"zero"); Throws(()=>AcerHardware.SpeedPacket(2,50),"fan"); Throws(()=>AcerHardware.ModePacket(4),"mode");
            });
            test("Curve interpolation, bounds and monotonicity", delegate {
                var s=new Settings(); Check(Policy.Curve(20,s)==30 && Policy.Curve(60,s)==48 && Policy.Curve(100,s)==100,"curve");
                for(int t=1;t<115;t++) Check(Policy.Curve(t,s)<=Policy.Curve(t+1,s),"monotonic");
                s.Points[2]=31; Throws(s.Validate,"descending");
            });
            test("Edited temperatures change the curve for CPU and GPU", delegate {
                var s = new Settings { Mode = Mode.Curve, Temperatures = new[] { 35, 45, 55, 65, 75 } };
                var target = new Policy().Decide(s, R(60, 45));
                Check(target.Cpu == 65 && target.Gpu == 40 && Policy.Curve(75, s) == 100, "edited curve");
                var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
                var roundTrip = serializer.Deserialize<Settings>(serializer.Serialize(s));
                Check(roundTrip.Temperatures[0] == 35 && roundTrip.Temperatures[4] == 75, "persist edited temperatures");
                var legacy = serializer.Deserialize<Settings>("{\"Points\":[30,50,55,75,100]}");
                legacy.Validate(); Check(legacy.Temperatures[4] == 85 && legacy.Points[1] == 50, "legacy defaults");
                s.Temperatures[1] = s.Temperatures[0]; Throws(s.Validate, "duplicate");
                s.Temperatures[1] = 45; s.Temperatures[4] = 86; Throws(s.Validate, "last too high");
            });
            test("Hybrid engage / hysteresis / release / new cycle", delegate {
                var s=new Settings { Mode=Mode.Hybrid }; var p=new Policy();
                Check(p.Decide(s,R(69)).Behavior==1,"before"); Check(p.Decide(s,R(70)).Behavior==3,"engage");
                Check(p.Decide(s,R(67)).Behavior==3,"retain"); Check(p.Decide(s,R(65)).Behavior==1,"release"); Check(p.Decide(s,R(69)).Behavior==1,"remain auto");
            });
            test("Zero offsets keep hybrid automatic", delegate { var s=new Settings { Mode=Mode.Hybrid, CpuOffset=0, GpuOffset=0 }; Check(new Policy().Decide(s,R(80)).Behavior==1,"zero offsets"); });
            test("High CPU or GPU overrides manual, retained until 85 C", delegate {
                var s=new Settings { Mode=Mode.Manual, Cpu=30, Gpu=30 }; var p=new Policy();
                Check(p.Decide(s,R(90)).Behavior==2,"90"); Check(p.Decide(s,R(86)).Behavior==2,"hysteresis"); Check(p.Decide(s,R(85)).Behavior==3,"85"); Check(p.Decide(s,R(50,91)).Behavior==2,"GPU");
            });
            test("Monitor and Acer auto preserve manufacturer policy at high temperature", delegate {
                Check(new Policy().Decide(new Settings(),R(99)).Behavior==0,"monitor"); Check(new Policy().Decide(new Settings { Mode=Mode.Auto },R(99)).Behavior==1,"auto");
            });
            test("Missing or out-of-range sensors and invalid thresholds rejected", delegate {
                Throws(()=>AcerHardware.Validate(R(0)),"missing"); Throws(()=>AcerHardware.Validate(R(116)),"invalid"); var s=new Settings { Engage=65, Release=65 }; Throws(s.Validate,"threshold");
            });
            test("Monitor startup performs no writes; close restores only when owned", delegate {
                var f=new Fake(); var c=new Controller(f); c.Step(new Settings(),R(60)); c.Restore(); Check(f.Calls.Count==0,"passive");
                c.Step(new Settings { Mode=Mode.Manual },R(60)); c.Restore(); Check(f.Calls.Count==2 && f.Calls[1]=="auto" && !c.Owned,"restore");
            });
            test("Write failure attempts auto restoration and surfaces error", delegate {
                var f=new Fake { FailWrite=true }; var c=new Controller(f); Throws(()=>c.Step(new Settings { Mode=Mode.Max },R(60)),"failure");
                Check(f.Calls.Count==2 && f.Calls[1]=="auto" && !c.Owned,"rollback");
            });
            test("Failed restoration retains ownership for watchdog retry", delegate {
                var f=new Fake { FailWrite=true, FailAuto=true }; var c=new Controller(f); Throws(()=>c.Step(new Settings { Mode=Mode.Max },R(60)),"failure"); Check(c.Owned,"keep owner"); f.FailAuto=false; c.Restore(); Check(!c.Owned,"retry");
            });
            test("Watchdog gate prevents hardware writes after lease expiration", delegate {
                var f=new Fake(); var c=new Controller(f); c.BeforeWrite=()=>{ throw new Exception("expired"); }; Throws(()=>c.Step(new Settings { Mode=Mode.Max },R(60)),"gate"); Check(f.Calls.Count==0,"no writes");
            });
            test("A single Acer mode change can be reapplied; repeated conflicts yield to automatic", delegate {
                var f = new Fake();
                var controller = new Controller(f);
                var s = new Settings { Mode = Mode.Max };
                controller.Step(s, R(60));
                controller.Step(s, R(61));
                Check(f.Calls.Count == 2 && f.Calls[1] == "max", "reapplied after transient adjustment");
                try { controller.Step(s, R(62)); throw new Exception("expected conflict"); }
                catch (FanModeConflict) { }
                controller.Restore();
                Check(!controller.Owned && f.Calls.Count == 2, "automatic already confirmed; no fighting with Acer");
                controller.Step(new Settings(), R(63));
                Check(f.Calls.Count == 2, "monitoring continues after conflict");
            });
            test("Dedicated GPU off (temperature 0) keeps fan control working", delegate {
                AcerHardware.Validate(R(60, 0));
                Throws(()=>AcerHardware.Validate(R(60, -1)), "negative GPU");
                var s = new Settings { Mode = Mode.Curve };
                var t = new Policy().Decide(s, R(75, 0));
                Check(t.Behavior == 3 && t.Cpu == 75 && t.Gpu == 75, "curve: GPU fan follows CPU while GPU is off");
                s.Mode = Mode.Manual; s.Cpu = 40; s.Gpu = 80;
                t = new Policy().Decide(s, R(60, 0)); Check(t.Behavior == 3 && t.Cpu == 40 && t.Gpu == 80, "manual with GPU off");
                s.Mode = Mode.Hybrid; var p = new Policy();
                Check(p.Decide(s, R(69, 0)).Behavior == 1 && p.Decide(s, R(70, 0)).Behavior == 3, "hybrid with GPU off");
                Check(new Policy().Decide(new Settings { Mode = Mode.Manual }, R(90, 0)).Behavior == 2, "CPU emergency with GPU off");
                var f = new Fake(); var c = new Controller(f);
                c.Step(new Settings { Mode = Mode.Manual, Cpu = 50, Gpu = 70 }, R(60, 0));
                Check(f.Calls.Count == 1 && f.Calls[0] == "manual:50:70", "hardware write with GPU off");
            });
            test("Acer power profiles: packets, supported mask and validation", delegate {
                Check(Profiles.SetPacket(Profiles.Turbo) == 0x050B && Profiles.SetPacket(Profiles.Eco) == 0x060B && Profiles.SetPacket(Profiles.Quiet) == 0x000B, "set packets");
                Throws(() => Profiles.SetPacket(2), "unknown profile 2");
                Throws(() => Profiles.SetPacket(7), "unknown profile 7");
                foreach (int v in Profiles.Order) Check(Profiles.Supported(0x73, v), "mask 0x73 supports " + v);
                Check(!Profiles.Supported(0x42, Profiles.Turbo) && Profiles.Supported(0x42, Profiles.Eco) && Profiles.Supported(0x42, Profiles.Balanced), "battery-like mask");
                Check(Profiles.Name(Profiles.Balanced) == "Balanceado" && Profiles.Name(9).StartsWith("Desconhecido"), "names");
            });
            test("Own profile change does not count as a fan-mode conflict", delegate {
                var f = new Fake(); var c = new Controller(f);
                var s = new Settings { Mode = Mode.Manual, Cpu = 50, Gpu = 70 };
                var r = R(60); r.CpuMode = r.GpuMode = 1;
                c.Step(s, r);                                       // assumes control (manual)
                var turbo = R(60); turbo.CpuMode = turbo.GpuMode = 2; // firmware switched fans to max (Turbo)
                c.ExternalChangeExpected(); c.Step(s, turbo);
                c.ExternalChangeExpected(); c.Step(s, turbo);       // twice within 15 s: still no conflict
                Check(f.Calls.Count == 3 && f.Calls[2] == "manual:50:70", "reapplied after own profile change");
                bool conflict = false;
                try { c.Step(s, turbo); c.Step(s, turbo); } catch (FanModeConflict) { conflict = true; }
                Check(conflict, "external repeated change is still detected");
            });
            test("History CSV keeps clocks and power; old 6-column files still load", delegate {
                var a = new Sample { Time = new DateTime(2026, 12, 24, 2, 10, 5), Cpu = 70, Gpu = 44, CpuRpm = 5200, GpuRpm = 4700, Mode = 5, CpuMhz = 2157, GpuMhz = 1095, CpuW10 = 543, GpuW10 = 71, CpuPct = 37, GpuPct = 88, RamPct = 46, RamGb10 = 146, VirtGb10 = 450, VirtLimGb10 = 477 };
                Sample b;
                Check(History.TryParse(History.Format(a), out b) && b.CpuMhz == 2157 && b.GpuMhz == 1095 && b.CpuW10 == 543 && b.GpuW10 == 71 && b.CpuPct == 37 && b.GpuPct == 88 && b.RamPct == 46 && b.RamGb10 == 146 && b.VirtGb10 == 450 && b.VirtLimGb10 == 477 && b.Gpu == 44 && b.Mode == 5, "roundtrip with telemetry");
                Check(History.TryParse("2026-12-24 02:10:05;70;44;5200;4700;Curva;2157;1095;54,3;7,1", out b) && b.CpuMhz == 2157 && b.CpuPct == -1 && b.GpuPct == -1 && b.VirtGb10 == -1, "1.4.1 format");
                Check(History.Format(a).EndsWith(";2157;1095;54,3;7,1;37;88;46;14,6;45,0;47,7"), "pt-BR decimal comma for Excel: " + History.Format(a));
                var off = new Sample { Time = a.Time, Cpu = 60, Gpu = 0, CpuRpm = 4000, GpuRpm = 2200, Mode = 1, CpuMhz = 3100, GpuMhz = -1, CpuW10 = 300, GpuW10 = -1, CpuPct = 12, GpuPct = -1, RamPct = -1, RamGb10 = -1, VirtGb10 = -1, VirtLimGb10 = -1 };
                Check(History.TryParse(History.Format(off), out b) && b.Gpu == 0 && b.GpuMhz == -1 && b.GpuW10 == -1 && b.CpuW10 == 300 && b.CpuPct == 12 && b.GpuPct == -1, "GPU off keeps blanks");
                Check(History.TryParse("2026-12-21 14:29:36;68;52;3150;2800;Curva", out b) && b.Cpu == 68 && b.CpuMhz == -1 && b.CpuW10 == -1 && b.Mode == 5, "old format");
                var st = ModeStats.Compute(new[] { a, off });
                Check(st.Count == 2, "two modes");
                foreach (var m in st) if (m.Mode == 5) Check(Math.Abs(m.CpuWAvg - 54.3) < 0.01 && Math.Abs(m.GpuWAvg - 7.1) < 0.01, "power averages"); else Check(m.GpuWAvg < 0 && Math.Abs(m.CpuWAvg - 30) < 0.01, "GPU off power average");
            });
            test("Independent CPU/GPU requests and upper clamping", delegate {
                var s=new Settings { Mode=Mode.Manual, Cpu=40, Gpu=80 }; var t=new Policy().Decide(s,R(65)); Check(t.Cpu==40 && t.Gpu==80,"independent");
                s.Mode=Mode.Hybrid; s.CpuOffset=50; s.GpuOffset=50; t=new Policy().Decide(s,R(85,84)); Check(t.Cpu==100 && t.Gpu==100,"clamp");
            });
            test("Keyboard lighting: parse, packets, ranges and read-back comparison", delegate {
                var st = Lighting.Parse(new byte[] { 3, 5, 80, 0xFF, 2, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0 });
                Check(st.Effect == 3 && st.Speed == 5 && st.Brightness == 80 && st.Direction == 2, "parse wave");
                Throws(() => Lighting.Parse(new byte[] { 9, 5, 80, 0xFF, 2, 0, 0, 0, 3 }), "effect out of range on read");
                Throws(() => Lighting.Parse(new byte[] { 0, 0, 101, 0xFF, 0, 0, 0, 0, 3 }), "brightness out of range on read");
                var wave = new KbState { Effect = 3, Speed = 4, Brightness = 60, Direction = 1 };
                var pw = Lighting.SetPacket(wave);
                Check(pw.Length == 16 && pw[0] == 3 && pw[1] == 4 && pw[2] == 60 && pw[3] == 8 && pw[4] == 1 && pw[9] == 1 && pw[8] == 0 && pw[15] == 0, "wave packet");
                var stat = Lighting.Normalize(new KbState { Effect = 0, Speed = 7, Brightness = 100, Direction = 2, R = 10, G = 20, B = 30 });
                var ps = Lighting.SetPacket(stat);
                Check(ps[1] == 0 && ps[3] == 0 && ps[4] == 0 && ps[5] == 10 && ps[6] == 20 && ps[7] == 30 && ps[9] == 1, "static packet");
                Check(Lighting.Normalize(new KbState { Effect = 2, Speed = 3, Brightness = 50, Direction = 1, R = 255 }).R == 0, "neon has no color");
                Throws(() => Lighting.SetPacket(new KbState { Effect = 8, Speed = 1, Brightness = 50, Direction = 1 }), "effect 8");
                Throws(() => Lighting.SetPacket(new KbState { Effect = 1, Speed = 10, Brightness = 50, Direction = 1 }), "speed 10");
                Throws(() => Lighting.SetPacket(new KbState { Effect = 1, Speed = 0, Brightness = 50, Direction = 1 }), "speed 0 with motion");
                Throws(() => Lighting.SetPacket(new KbState { Effect = 1, Speed = 3, Brightness = 101, Direction = 1 }), "brightness 101");
                Throws(() => Lighting.SetPacket(new KbState { Effect = 1, Speed = 3, Brightness = 50, Direction = 3 }), "direction 3");
                Throws(() => Lighting.SetPacket(new KbState { Effect = 0, Speed = 3, Brightness = 50 }), "static with speed");
                Check(Lighting.ZonePacket(4, System.Drawing.Color.FromArgb(0x11, 0x22, 0x33)) == 0x33221104UL, "zone packet");
                Throws(() => Lighting.ZonePacket(3, System.Drawing.Color.Red), "zone 3");
                var zc = Lighting.ZoneColor(0x33221100UL); Check(zc.R == 0x11 && zc.G == 0x22 && zc.B == 0x33, "zone color");
                Throws(() => Lighting.ZoneColor(0x33221101UL), "zone status");
                Check(Lighting.Mismatch(wave, new KbState { Effect = 3, Speed = 4, Brightness = 60, Direction = 1 }) == null, "same state");
                Check(Lighting.Mismatch(wave, new KbState { Effect = 3, Speed = 4, Brightness = 40, Direction = 1 }) != null, "brightness differs");
                var demoKb = new DemoHardware(); demoKb.KbSet(stat); Check(Lighting.Mismatch(stat, demoKb.KbGet()) == null, "demo write/read-back");
                Check(Lighting.WriteAllowedFrom == new DateTime(2027, 1, 2), "write lock date");
            });
            test("Color wheel math: RGB <-> HSV round trip", delegate {
                var cases = new[] { System.Drawing.Color.FromArgb(255, 0, 0), System.Drawing.Color.FromArgb(0, 255, 0), System.Drawing.Color.FromArgb(0, 0, 255),
                    System.Drawing.Color.FromArgb(0, 0, 0), System.Drawing.Color.FromArgb(255, 255, 255), System.Drawing.Color.FromArgb(128, 128, 128),
                    System.Drawing.Color.FromArgb(255, 255, 0), System.Drawing.Color.FromArgb(0, 255, 255), System.Drawing.Color.FromArgb(255, 0, 255),
                    System.Drawing.Color.FromArgb(0, 174, 199), System.Drawing.Color.FromArgb(160, 0, 255) };
                foreach (var c in cases) {
                    double h, s, v; ColorMath.ToHsv(c, out h, out s, out v);
                    var back = ColorMath.FromHsv(h, s, v);
                    Check(back.R == c.R && back.G == c.G && back.B == c.B, "round trip " + c.R + "," + c.G + "," + c.B);
                }
                double hh, ss, vv;
                ColorMath.ToHsv(System.Drawing.Color.FromArgb(255, 0, 0), out hh, out ss, out vv); Check(hh == 0 && ss == 1 && vv == 1, "red hsv");
                ColorMath.ToHsv(System.Drawing.Color.FromArgb(0, 255, 0), out hh, out ss, out vv); Check(Math.Abs(hh - 120) < 1e-9 && ss == 1, "green hsv");
                ColorMath.ToHsv(System.Drawing.Color.FromArgb(0, 0, 255), out hh, out ss, out vv); Check(Math.Abs(hh - 240) < 1e-9, "blue hsv");
                ColorMath.ToHsv(System.Drawing.Color.FromArgb(0, 0, 0), out hh, out ss, out vv); Check(ss == 0 && vv == 0, "black hsv");
                ColorMath.ToHsv(System.Drawing.Color.FromArgb(255, 255, 255), out hh, out ss, out vv); Check(ss == 0 && vv == 1, "white hsv");
                ColorMath.ToHsv(System.Drawing.Color.FromArgb(128, 128, 128), out hh, out ss, out vv); Check(ss == 0 && Math.Abs(vv - 128 / 255.0) < 1e-9, "gray hsv");
                System.Drawing.Color hx; Check(ColorMath.TryHex("#00AEC7", out hx) && hx.R == 0 && hx.G == 174 && hx.B == 199 && ColorMath.ToHex(hx) == "#00AEC7", "hex");
                Check(!ColorMath.TryHex("#12345", out hx) && !ColorMath.TryHex("#GGGGGG", out hx), "bad hex");
            });
            return string.Join(Environment.NewLine, report) + Environment.NewLine + report.Count + " tests passed. No hardware writes.";
        }
    }
}
