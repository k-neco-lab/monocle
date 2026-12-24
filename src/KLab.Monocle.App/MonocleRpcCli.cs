using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using KLab.Monocle.Core;
using KLab.Monocle.Testing;

namespace KLab.Monocle.App;

internal static class MonocleRpcCli
{
    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };

    public static int RunDriverCommand(MonocleCliOptions options)
    {
        string driverDir = options.ResolveDriverDirectory();
        string? vrPathReg = DriverInstaller.FindVrPathReg(options.SteamVrPath);

        DriverInstallResult res = options.DriverCommand switch
        {
            DriverSubcommand.Install => DriverInstaller.AddDriver(driverDir, vrPathReg),
            DriverSubcommand.Uninstall => DriverInstaller.RemoveDriver(driverDir, vrPathReg),
            _ => DriverInstaller.ShowStatus(vrPathReg),
        };

        var payload = new JsonObject
        {
            ["ok"] = res.Success,
            ["command"] = options.DriverCommand.ToString().ToLowerInvariant(),
            ["driverDirectory"] = driverDir,
            ["vrPathReg"] = vrPathReg,
            ["registered"] = DriverInstaller.IsDriverListedInOutput(res.Output, driverDir),
            ["exitCode"] = res.ExitCode,
            ["output"] = res.Output.Trim(),
        };
        if (!string.IsNullOrWhiteSpace(res.Error))
        {
            payload["error"] = res.Error.Trim();
        }

        Console.WriteLine(payload.ToJsonString(PrettyJson));
        return res.Success ? 0 : 1;
    }

    public static async Task<int> RunRpcCommandAsync(MonocleCliOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.RpcSubcommand))
        {
            PrintError("Missing RPC subcommand. Run 'Monocle.exe --help' for usage.");
            return 2;
        }

        try
        {
            (string method, JsonNode? parameters) = BuildRpcCall(options.RpcSubcommand, options.RpcArgs);
            await using MonocleTestClient client = await MonocleTestClient
                .ConnectPipeAsync(options.RpcPipe, options.RpcTimeoutMs)
                .ConfigureAwait(false);

            using JsonDocument result = await client.CallRawAsync(method, parameters).ConfigureAwait(false);
            string formatted = JsonSerializer.Serialize(result.RootElement, PrettyJson);
            Console.WriteLine(formatted);
            return 0;
        }
        catch (MonocleRpcException rpcEx)
        {
            var err = new JsonObject
            {
                ["ok"] = false,
                ["code"] = rpcEx.Code,
                ["message"] = rpcEx.RpcMessage,
            };
            if (!string.IsNullOrEmpty(rpcEx.ErrorData))
            {
                err["data"] = rpcEx.ErrorData;
            }
            Console.Error.WriteLine(err.ToJsonString(PrettyJson));
            return 1;
        }
        catch (Exception ex)
        {
            PrintError(ex.Message);
            return 1;
        }
    }

    internal static (string Method, JsonNode? Parameters) BuildRpcCall(string subcommand, IReadOnlyList<string> args)
    {
        var parsed = ParsedArgs.Parse(args);
        switch (subcommand.ToLowerInvariant())
        {
            case "ping":
                return ("monocle.ping", null);

            case "state":
            case "get-state":
                return ("monocle.getState", null);

            case "wait-frames":
            {
                var p = new JsonObject
                {
                    ["count"] = parsed.GetInt("count", 0, 1),
                    ["timeoutMs"] = parsed.GetInt("timeout-ms", 1, 5000),
                };
                return ("monocle.waitFrames", p);
            }

            case "step":
            {
                var p = new JsonObject
                {
                    ["dt"] = parsed.GetFloat("dt", 0, 1f / 90f),
                    ["frames"] = parsed.GetInt("frames", 1, 1),
                };
                if (parsed.HasAnyFlag("forward", "backward", "left", "right", "up", "down", "sprint", "alt", "ctrl"))
                {
                    p["move"] = new JsonObject
                    {
                        ["forward"] = parsed.GetFlag("forward"),
                        ["backward"] = parsed.GetFlag("backward"),
                        ["left"] = parsed.GetFlag("left"),
                        ["right"] = parsed.GetFlag("right"),
                        ["up"] = parsed.GetFlag("up"),
                        ["down"] = parsed.GetFlag("down"),
                        ["sprint"] = parsed.GetFlag("sprint"),
                        ["altHeld"] = parsed.GetFlag("alt"),
                        ["ctrlHeld"] = parsed.GetFlag("ctrl"),
                    };
                }
                return ("monocle.step", p);
            }

            case "set-mode":
            {
                var p = new JsonObject();
                if (parsed.TryGetString("mode", 0) is string mode)
                {
                    p["mode"] = mode;
                }
                if (parsed.TryGetString("hand", 1) is string hand)
                {
                    p["activeHand"] = hand;
                }
                if (parsed.TryGetString("run-mode") is string runMode)
                {
                    p["runMode"] = runMode;
                }
                if (p.Count == 0)
                {
                    throw new ArgumentException("set-mode requires --mode <fps|pointer> and/or --run-mode <test|experience>.");
                }
                return ("monocle.setMode", p);
            }

            case "set-hmd":
            {
                float x = parsed.GetRequiredFloat("x", 0);
                float y = parsed.GetRequiredFloat("y", 1);
                float z = parsed.GetRequiredFloat("z", 2);
                var p = new JsonObject
                {
                    ["position"] = new JsonArray(x, y, z),
                    ["yawDegrees"] = parsed.GetFloat("yaw", 3, 0f),
                    ["pitchDegrees"] = parsed.GetFloat("pitch", 4, 0f),
                    ["rollDegrees"] = parsed.GetFloat("roll", 5, 0f),
                };
                return ("monocle.setHmdPose", p);
            }

            case "set-hand":
            {
                string hand = parsed.GetString("hand", 0, "right");
                var p = new JsonObject { ["hand"] = hand };
                if (parsed.GetFlag("clear"))
                {
                    p["clear"] = true;
                }
                else
                {
                    p["position"] = new JsonArray(
                        parsed.GetRequiredFloat("x", 1),
                        parsed.GetRequiredFloat("y", 2),
                        parsed.GetRequiredFloat("z", 3));
                    p["rotation"] = new JsonArray(
                        parsed.GetFloat("qx", 4, 0f),
                        parsed.GetFloat("qy", 5, 0f),
                        parsed.GetFloat("qz", 6, 0f),
                        parsed.GetFloat("qw", 7, 1f));
                    p["connected"] = !parsed.GetFlag("disconnected");
                }
                return ("monocle.setHandPose", p);
            }

            case "aim-uv":
            {
                var p = new JsonObject
                {
                    ["u"] = parsed.GetRequiredFloat("u", 0),
                    ["v"] = parsed.GetRequiredFloat("v", 1),
                };
                if (parsed.TryGetFloat("focus") is float focus) p["focusDistanceMeters"] = focus;
                if (parsed.TryGetString("hand") is string hand) p["hand"] = hand;
                return ("monocle.aimUv", p);
            }

            case "aim-world":
            {
                float x = parsed.GetRequiredFloat("x", 0);
                float y = parsed.GetRequiredFloat("y", 1);
                float z = parsed.GetRequiredFloat("z", 2);
                var p = new JsonObject { ["target"] = new JsonArray(x, y, z) };
                if (parsed.TryGetString("hand") is string hand) p["hand"] = hand;
                return ("monocle.aimWorld", p);
            }

            case "set-input":
            {
                var p = new JsonObject
                {
                    ["hand"] = parsed.GetString("hand", 0, "right"),
                };
                if (parsed.GetFlag("reset")) p["reset"] = true;
                if (parsed.TryGetFloat("trigger") is float trigger) p["trigger"] = trigger;
                if (parsed.TryGetFloat("grip") is float grip) p["grip"] = grip;
                if (parsed.TryGetFloat("joy-x") is float jx) p["joystickX"] = jx;
                if (parsed.TryGetFloat("joy-y") is float jy) p["joystickY"] = jy;
                if (parsed.TryGetBool("system") is bool sys) p["systemClick"] = sys;
                if (parsed.TryGetBool("menu") is bool menu) p["menuClick"] = menu;
                if (parsed.TryGetBool("primary") is bool prim) p["primaryClick"] = prim;
                if (parsed.TryGetBool("secondary") is bool sec) p["secondaryClick"] = sec;
                if (parsed.TryGetBool("joystick-click") is bool jc) p["joystickClick"] = jc;
                if (parsed.TryGetBool("trigger-click") is bool tc) p["triggerClick"] = tc;
                if (parsed.TryGetBool("grip-click") is bool gc) p["gripClick"] = gc;
                if (parsed.TryGetBool("trigger-touch") is bool tt) p["triggerTouch"] = tt;
                if (parsed.TryGetBool("grip-touch") is bool gt) p["gripTouch"] = gt;
                if (parsed.TryGetBool("primary-touch") is bool pt) p["primaryTouch"] = pt;
                if (parsed.TryGetBool("secondary-touch") is bool st) p["secondaryTouch"] = st;
                if (parsed.TryGetBool("joystick-touch") is bool jt) p["joystickTouch"] = jt;
                if (parsed.TryGetBool("thumbrest-touch") is bool trt) p["thumbRestTouch"] = trt;
                if (parsed.TryGetString("curls") is string curlsStr)
                {
                    if (curlsStr.Equals("auto", StringComparison.OrdinalIgnoreCase))
                    {
                        p["fingerCurls"] = null;
                    }
                    else
                    {
                        string[] parts = curlsStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        if (parts.Length != 5)
                        {
                            throw new ArgumentException("--curls requires 5 comma-separated floats (thumb,index,middle,ring,pinky) or 'auto'.");
                        }
                        var arr = new JsonArray();
                        foreach (string part in parts)
                        {
                            arr.Add(float.Parse(part, CultureInfo.InvariantCulture));
                        }
                        p["fingerCurls"] = arr;
                    }
                }
                return ("monocle.setInput", p);
            }

            case "click":
            {
                var p = new JsonObject { ["button"] = parsed.GetRequiredString("button", 0) };
                if (parsed.TryGetString("hand") is string hand) p["hand"] = hand;
                if (parsed.TryGetBool("pressed") is bool pressed) p["pressed"] = pressed;
                if (parsed.TryGetFloat("duration") is float dur) p["durationSeconds"] = dur;
                if (parsed.TryGetFloat("dt") is float dt) p["dt"] = dt;
                return ("monocle.click", p);
            }

            case "drag":
            {
                var p = new JsonObject
                {
                    ["fromU"] = parsed.GetRequiredFloat("from-u", 0),
                    ["fromV"] = parsed.GetRequiredFloat("from-v", 1),
                    ["toU"] = parsed.GetRequiredFloat("to-u", 2),
                    ["toV"] = parsed.GetRequiredFloat("to-v", 3),
                    ["steps"] = parsed.GetInt("steps", -1, 10),
                    ["dt"] = parsed.GetFloat("dt", -1, 1f / 90f),
                    ["button"] = parsed.GetString("button", -1, "trigger"),
                };
                if (parsed.TryGetString("hand") is string hand) p["hand"] = hand;
                return ("monocle.drag", p);
            }

            case "scroll":
            {
                var p = new JsonObject
                {
                    ["notches"] = parsed.GetRequiredFloat("notches", 0),
                    ["ctrlHeld"] = parsed.GetFlag("ctrl"),
                };
                if (parsed.TryGetString("hand") is string hand) p["hand"] = hand;
                return ("monocle.scroll", p);
            }

            case "haptics":
            {
                var p = new JsonObject
                {
                    ["afterSequence"] = parsed.GetUInt64("after", 0, 0UL),
                };
                return ("monocle.getHaptics", p);
            }

            case "wait-haptic":
            {
                var p = new JsonObject
                {
                    ["afterSequence"] = parsed.GetUInt64("after", 0, 0UL),
                    ["minAmplitude"] = parsed.GetFloat("min-amplitude", -1, 0f),
                    ["timeoutMs"] = parsed.GetInt("timeout-ms", -1, 3000),
                };
                if (parsed.TryGetString("hand") is string hand) p["hand"] = hand;
                return ("monocle.waitHaptic", p);
            }

            case "capture":
            {
                var p = new JsonObject();
                string? outPath = parsed.TryGetString("out", 0)
                    ?? parsed.TryGetString("output")
                    ?? parsed.TryGetString("path");
                if (!string.IsNullOrWhiteSpace(outPath))
                {
                    p["outputPath"] = outPath;
                }
                p["includeBase64"] = parsed.GetFlag("base64") || string.IsNullOrWhiteSpace(outPath);
                return ("monocle.capturePng", p);
            }

            case "capture-burst":
            {
                var p = new JsonObject
                {
                    ["frameCount"] = parsed.TryGetString("frames") is not null
                        ? parsed.GetInt("frames", -1, 10)
                        : parsed.GetInt("count", 0, 10),
                    ["intervalFrames"] = parsed.TryGetString("interval-frames") is not null
                        ? parsed.GetInt("interval-frames", -1, 1)
                        : parsed.GetInt("interval", 1, 1),
                    ["savePngs"] = parsed.GetFlag("save-pngs"),
                };
                string? outDir = parsed.TryGetString("output-dir") ?? parsed.TryGetString("out-dir");
                if (!string.IsNullOrWhiteSpace(outDir))
                {
                    p["outputDir"] = outDir;
                }
                if (parsed.TryGetFloat("spike-threshold") is float spike)
                {
                    p["spikeThreshold"] = spike;
                }
                if (parsed.TryGetString("roi") is string roiStr)
                {
                    string[] parts = roiStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parts.Length != 4)
                    {
                        throw new ArgumentException("--roi requires 4 comma-separated integers (x,y,width,height).");
                    }
                    p["roi"] = new JsonArray(
                        int.Parse(parts[0], CultureInfo.InvariantCulture),
                        int.Parse(parts[1], CultureInfo.InvariantCulture),
                        int.Parse(parts[2], CultureInfo.InvariantCulture),
                        int.Parse(parts[3], CultureInfo.InvariantCulture));
                }
                return ("monocle.captureBurst", p);
            }

            case "scene-input":
            case "get-scene-input":
            {
                var p = new JsonObject
                {
                    ["reset"] = parsed.GetFlag("reset"),
                };
                return ("monocle.getSceneInputState", p);
            }

            case "set-perf":
            case "set-perf-profile":
            {
                var p = new JsonObject();
                if (parsed.GetFlag("reset")) p["reset"] = true;
                if (parsed.TryGetFloat("gpu-ms") is float gpuMs) p["sceneGpuLoadMs"] = (double)gpuMs;
                if (parsed.TryGetString("vram-mb") is not null) p["vramReservationMb"] = parsed.GetInt("vram-mb", -1, 0);
                if (parsed.TryGetString("cpu-threads") is not null) p["cpuContentionThreads"] = parsed.GetInt("cpu-threads", -1, 0);
                if (parsed.TryGetFloat("cpu-duty") is float cpuDuty) p["cpuContentionDuty"] = (double)cpuDuty;
                if (parsed.TryGetString("drop-every") is not null) p["frameDropEveryN"] = parsed.GetInt("drop-every", -1, 0);
                if (parsed.TryGetFloat("delay-ms") is float delayMs) p["extraFrameDelayMs"] = (double)delayMs;
                return ("monocle.setPerfProfile", p);
            }

            case "perf-telemetry":
            case "get-perf-telemetry":
            {
                var p = new JsonObject
                {
                    ["reset"] = parsed.GetFlag("reset"),
                };
                return ("monocle.getPerfTelemetry", p);
            }

            case "record-start":
            {
                var p = new JsonObject();
                if (parsed.TryGetString("path", 0) is string path) p["path"] = path;
                return ("monocle.recordStart", p);
            }

            case "record-stop":
            {
                var p = new JsonObject();
                if (parsed.TryGetString("path", 0) is string path) p["path"] = path;
                return ("monocle.recordStop", p);
            }

            case "replay":
            {
                var p = new JsonObject
                {
                    ["resetFirst"] = !parsed.GetFlag("no-reset"),
                };
                if (parsed.TryGetString("path", 0) is string path) p["path"] = path;
                if (parsed.TryGetString("jsonl") is string jsonl) p["jsonl"] = jsonl;
                return ("monocle.replay", p);
            }

            case "reset":
                return ("monocle.reset", null);

            case "shutdown":
                return ("monocle.shutdown", null);

            default:
                throw new ArgumentException($"Unknown RPC subcommand '{subcommand}'.");
        }
    }

    private static void PrintError(string message)
    {
        var obj = new JsonObject
        {
            ["ok"] = false,
            ["error"] = message,
        };
        Console.Error.WriteLine(obj.ToJsonString(PrettyJson));
    }

    private sealed class ParsedArgs
    {
        private readonly Dictionary<string, string?> _options = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _positionals = [];

        public static ParsedArgs Parse(IReadOnlyList<string> args)
        {
            var p = new ParsedArgs();
            for (int i = 0; i < args.Count; i++)
            {
                string token = args[i];
                if (token.StartsWith("--", StringComparison.Ordinal) && token.Length > 2)
                {
                    string key = token[2..];
                    int eq = key.IndexOf('=');
                    if (eq > 0)
                    {
                        p._options[key[..eq]] = key[(eq + 1)..];
                    }
                    else if (i + 1 < args.Count && !IsOptionToken(args[i + 1]))
                    {
                        p._options[key] = args[++i];
                    }
                    else
                    {
                        p._options[key] = null;
                    }
                }
                else
                {
                    p._positionals.Add(token);
                }
            }
            return p;
        }

        private static bool IsOptionToken(string token)
        {
            if (!token.StartsWith("--", StringComparison.Ordinal)) return false;
            return token.Length > 2 && char.IsLetter(token[2]);
        }

        public bool GetFlag(string name) =>
            _options.TryGetValue(name, out string? v) &&
            (v is null || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1" || v.Equals("on", StringComparison.OrdinalIgnoreCase));

        public bool HasAnyFlag(params string[] names) => names.Any(n => _options.ContainsKey(n));

        public bool? TryGetBool(string name)
        {
            if (!_options.TryGetValue(name, out string? v)) return null;
            if (v is null) return true;
            if (v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1" || v.Equals("on", StringComparison.OrdinalIgnoreCase)) return true;
            if (v.Equals("false", StringComparison.OrdinalIgnoreCase) || v == "0" || v.Equals("off", StringComparison.OrdinalIgnoreCase)) return false;
            throw new ArgumentException($"Invalid boolean value '{v}' for --{name}.");
        }

        public string? TryGetString(string name, int positionalIndex = -1)
        {
            if (_options.TryGetValue(name, out string? v) && v is not null) return v;
            if (positionalIndex >= 0 && positionalIndex < _positionals.Count) return _positionals[positionalIndex];
            return null;
        }

        public string GetString(string name, int positionalIndex, string defaultValue) =>
            TryGetString(name, positionalIndex) ?? defaultValue;

        public string GetRequiredString(string name, int positionalIndex) =>
            TryGetString(name, positionalIndex) ?? throw new ArgumentException($"Missing required argument '--{name}'.");

        public float? TryGetFloat(string name, int positionalIndex = -1)
        {
            string? raw = TryGetString(name, positionalIndex);
            if (raw is null) return null;
            return float.Parse(raw, CultureInfo.InvariantCulture);
        }

        public float GetFloat(string name, int positionalIndex, float defaultValue) =>
            TryGetFloat(name, positionalIndex) ?? defaultValue;

        public float GetRequiredFloat(string name, int positionalIndex) =>
            TryGetFloat(name, positionalIndex) ?? throw new ArgumentException($"Missing required float argument '--{name}'.");

        public int GetInt(string name, int positionalIndex, int defaultValue)
        {
            string? raw = TryGetString(name, positionalIndex);
            return raw is null ? defaultValue : int.Parse(raw, CultureInfo.InvariantCulture);
        }

        public ulong GetUInt64(string name, int positionalIndex, ulong defaultValue)
        {
            string? raw = TryGetString(name, positionalIndex);
            return raw is null ? defaultValue : ulong.Parse(raw, CultureInfo.InvariantCulture);
        }
    }
}
