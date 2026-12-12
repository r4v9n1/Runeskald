using System;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

// Test-only mods for the in-game check of Runeskald Preloader; never shipped.
// Built twice: the normal build has every probe; the TWIN_B build has only a second copy of the Twin plugin under another ID.
#if !TWIN_B
namespace RspProbe.Missing
{
    [BepInPlugin("r4v9n1.rspprobe.missing", "RSP Probe Missing", "0.0.1")]
    [BepInDependency("r4v9n1.rspprobe.nothere")]
    public sealed class MissingPlugin : BaseUnityPlugin { }
}

namespace RspProbe.Thrower
{
    [BepInPlugin("r4v9n1.rspprobe.thrower", "RSP Probe Thrower", "0.0.1")]
    public sealed class ThrowerPlugin : BaseUnityPlugin
    {
        private float _at;
        private int _thrown;
        private string _nothing;

        private void Awake() { _at = Time.realtimeSinceStartup + 3f; }

        private void Update()
        {
            if (_thrown >= 3 || Time.realtimeSinceStartup < _at) return;
            _thrown++;
            _at = Time.realtimeSinceStartup + 1f;
            Explode();
        }

        private void Explode() { Logger.LogInfo("length " + _nothing.Length); }
    }
}

namespace RspProbe.Doubler
{
    /// <summary>Makes every duplicate the activity view looks for: a patch applied twice, a handler added twice,
    /// a key that Runeskald also uses, a console command, and a network message name registered twice.</summary>
    [BepInPlugin("r4v9n1.rspprobe.doubler", "RSP Probe Doubler", "0.0.1")]
    public sealed class DoublerPlugin : BaseUnityPlugin
    {
        private bool _rpcDone;

        private void Awake()
        {
            var h = new Harmony("r4v9n1.rspprobe.doubler");
            h.PatchAll(typeof(SpawnPatch));
            h.PatchAll(typeof(SpawnPatch)); // the mistake under test
            ZNet.WorldSaveStarted += OnSave;
            ZNet.WorldSaveStarted += OnSave; // the mistake under test
            Config.Bind("Keys", "Open", new KeyboardShortcut(KeyCode.F7, KeyCode.LeftControl), "same as Runeskald's hotkey");
            new Terminal.ConsoleCommand("rspprobe", "probe command", args => { });
        }

        private static void OnSave() { }

        private void Update()
        {
            if (_rpcDone || Player.m_localPlayer == null || ZRoutedRpc.instance == null) return;
            _rpcDone = true;
            ZRoutedRpc.instance.Register("RspProbe.Ping", new Action<long>(OnPing));
            ZRoutedRpc.instance.Register("RspProbe.Ping", new Action<long>(OnPing)); // throws: the name is taken
        }

        private static void OnPing(long sender) { }
    }

    [HarmonyPatch(typeof(Player), "OnSpawned")]
    internal static class SpawnPatch
    {
        private static void Postfix() { }
    }
}

namespace RspProbe.AwakeThrow
{
    /// <summary>PS3: a mod whose Awake throws. Does BepInEx still count it as loaded?</summary>
    [BepInPlugin("r4v9n1.rspprobe.awakethrow", "RSP Probe Awake Throw", "0.0.1")]
    public sealed class AwakeThrowPlugin : BaseUnityPlugin
    {
        private void Awake() { throw new InvalidOperationException("probe: Awake failed on purpose"); }
    }
}

namespace RspProbe.WorldThrow
{
    /// <summary>PS3: a patch that throws when a world loads, and P-B1: does a wrapped Unity log handler see exception objects?</summary>
    [BepInPlugin("r4v9n1.rspprobe.worldthrow", "RSP Probe World Throw", "0.0.1")]
    public sealed class WorldThrowPlugin : BaseUnityPlugin
    {
        internal static BepInEx.Logging.ManualLogSource Log;
        private void Awake()
        {
            Log = Logger;
            new Harmony("r4v9n1.rspprobe.worldthrow").PatchAll(typeof(GameStartPatch));
            Debug.unityLogger.logHandler = new CountingHandler(Debug.unityLogger.logHandler);
            Application.logMessageReceived += OnUnityLog;
        }

        private static int _raw;

        // P-B2: the exact stack text Unity hands to log listeners (BepInEx forwards it as "message\nStack trace:\n" + this).
        private static void OnUnityLog(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Exception || _raw >= 6 || Log == null) return;
            _raw++;
            Log.LogInfo("P-B2 raw " + _raw + ": " + condition + " || " + (stackTrace ?? "(null)").Replace("\r", "\\r").Replace("\n", " \\n "));
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    internal static class GameStartPatch
    {
        private static void Postfix() { throw new InvalidOperationException("probe: world load patch failed on purpose"); }
    }

    internal sealed class CountingHandler : ILogHandler
    {
        private readonly ILogHandler _inner;
        private int _seen;
        public CountingHandler(ILogHandler inner) { _inner = inner; }

        public void LogException(Exception exception, UnityEngine.Object context)
        {
            _seen++;
            if (_seen <= 10 && WorldThrowPlugin.Log != null)
                WorldThrowPlugin.Log.LogInfo("P-B1 exception object " + _seen + ": " + (exception != null ? exception.GetType().FullName + " from " + (exception.TargetSite != null && exception.TargetSite.DeclaringType != null ? exception.TargetSite.DeclaringType.Assembly.GetName().Name : "?") : "null"));
            _inner.LogException(exception, context);
        }

        public void LogFormat(LogType logType, UnityEngine.Object context, string format, params object[] args) { _inner.LogFormat(logType, context, format, args); }
    }
}
#endif

namespace RspProbe.Twin
{
    /// <summary>The same mod installed twice under two IDs (PF5).</summary>
#if TWIN_B
    [BepInPlugin("r4v9n1.rspprobe.twin.b", "RSP Probe Twin B", "0.0.1")]
#else
    [BepInPlugin("r4v9n1.rspprobe.twin.a", "RSP Probe Twin A", "0.0.1")]
#endif
    public sealed class TwinPlugin : BaseUnityPlugin { }
}
