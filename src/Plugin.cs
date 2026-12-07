using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
#if MELON
using MelonLoader;
#else
using BepInEx;
using BepInEx.Logging;
#endif
using HarmonyLib;
using Netcode.Transports.Facepunch;
using Newtonsoft.Json;
using RJ;
using Steamworks;
using Steamworks.Data;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

#if MELON
[assembly: MelonInfo(typeof(MechaSimultacticsFixes.Plugin), MechaSimultacticsFixes.Plugin.Name, MechaSimultacticsFixes.Plugin.Version, "local")]
#endif

namespace MechaSimultacticsFixes
{
#if MELON

    internal sealed class MelonLogShim
    {
        public void LogInfo(object message) { MelonLogger.Msg(message); }
        public void LogWarning(object message) { MelonLogger.Warning(message); }
        public void LogError(object message) { MelonLogger.Error(message); }
    }

    public class Plugin : MelonMod
#else
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
#endif
    {
        public const string Guid = "local.mechasimultactics.fixes";
        public const string Name = "Mecha Simultactics Fixes";
        public const string Version = "1.5.0";
        public const string TestedBuild = "Build_47915961099";

#if MELON
        internal static readonly MelonLogShim Log = new MelonLogShim();

        public override void OnInitializeMelon()
        {
#else
        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
#endif
            CheckBuild();

            var harmony = new HarmonyLib.Harmony(Guid);
            int ok = 0;
            ok += TryPatch(harmony, "breaker NRE fix", () =>
            {
                MethodInfo target = AccessTools.Method(typeof(MechaActorController), "GetPossibleBreakerActions");
                if (target == null) throw new MissingMethodException("MechaActorController.GetPossibleBreakerActions");
                if (BreakerFix.CacheRef == null) throw new MissingFieldException("MechaActorController.cachedPossibleBreakerActions");
                harmony.Patch(target, finalizer: new HarmonyMethod(typeof(BreakerFix), nameof(BreakerFix.Finalizer)));
            });
            ok += TryPatch(harmony, "mismatched-connections log throttle", () =>
            {
                MethodInfo target = AccessTools.Method(typeof(TurnBasedGameController), "SynchronizeConnections");
                if (target == null) throw new MissingMethodException("TurnBasedGameController.SynchronizeConnections");
                harmony.Patch(target, transpiler: new HarmonyMethod(typeof(LogThrottle), nameof(LogThrottle.Transpiler)));
                if (LogThrottle.Replaced == 0) throw new Exception("no Debug.Log call found in SynchronizeConnections");
                if (SyncHeal.Replaced == 0) throw new Exception("no ForceDisconnectPlayer call found in SynchronizeConnections");
            });
            ok += TryPatch(harmony, "abandon witness lobby-chat fast path", () =>
            {
                MethodInfo sendTarget = AccessTools.Method(typeof(NetworkPlayer), "SendWitnessedAbandonToAll");
                MethodInfo recvTarget = AccessTools.Method(typeof(SteamNetworkService), "OnChatMessage_HandleMessageType");
                if (sendTarget == null) throw new MissingMethodException("NetworkPlayer.SendWitnessedAbandonToAll");
                if (recvTarget == null) throw new MissingMethodException("SteamNetworkService.OnChatMessage_HandleMessageType");
                harmony.Patch(sendTarget, postfix: new HarmonyMethod(typeof(AbandonFastPath), nameof(AbandonFastPath.Postfix)));
                harmony.Patch(recvTarget, prefix: new HarmonyMethod(typeof(AbandonFastPath), nameof(AbandonFastPath.Prefix)));
            });
            ok += TryPatch(harmony, "NGO step fast path", () =>
            {
                MethodInfo awakeTarget = AccessTools.Method(typeof(SteamNetworkService), "OnAwake");
                MethodInfo stepTarget = AccessTools.Method(typeof(SteamNetworkService), "BroadcastReplayStep");
                if (awakeTarget == null) throw new MissingMethodException("SteamNetworkService.OnAwake");
                if (stepTarget == null) throw new MissingMethodException("SteamNetworkService.BroadcastReplayStep");
                harmony.Patch(awakeTarget, postfix: new HarmonyMethod(typeof(StepFastPath), nameof(StepFastPath.OnAwakePostfix)));
                harmony.Patch(stepTarget, postfix: new HarmonyMethod(typeof(StepFastPath), nameof(StepFastPath.BroadcastPostfix)));
            });
            ok += TryPatch(harmony, "targeted connect retry", () =>
            {
                MethodInfo target = AccessTools.Method(typeof(NetworkService), "AreAllPlayersFinishedConnectingToEachOther");
                if (target == null) throw new MissingMethodException("NetworkService.AreAllPlayersFinishedConnectingToEachOther");
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(ConnectRetry), nameof(ConnectRetry.Postfix)));
            });
            ok += TryPatch(harmony, "connect dedupe + staggered initiation", () =>
            {
                MethodInfo dedupeTarget = AccessTools.Method(typeof(SteamNetworkService), "ConnectHostlessPeer");
                MethodInfo staggerTarget = AccessTools.Method(typeof(SteamNetworkService), "ConnectPeers");
                MethodInfo acceptTarget = ConnectScale.FindOnConnecting();
                if (dedupeTarget == null) throw new MissingMethodException("SteamNetworkService.ConnectHostlessPeer");
                if (staggerTarget == null) throw new MissingMethodException("SteamNetworkService.ConnectPeers");
                if (acceptTarget == null) throw new MissingMethodException("FacepunchTransport.OnConnecting");
                harmony.Patch(dedupeTarget, prefix: new HarmonyMethod(typeof(ConnectScale), nameof(ConnectScale.ConnectHostlessPeerPrefix)));
                harmony.Patch(staggerTarget, prefix: new HarmonyMethod(typeof(ConnectScale), nameof(ConnectScale.ConnectPeersPrefix)));
                harmony.Patch(acceptTarget, prefix: new HarmonyMethod(typeof(ConnectScale), nameof(ConnectScale.OnConnectingPrefix)));
            });
            ok += TryPatch(harmony, "modded-peer presence + lobby browser tag", () =>
            {
                MethodInfo enteredTarget = AccessTools.Method(typeof(SteamNetworkService), "OnLobbyEntered");
                MethodInfo updateTarget = AccessTools.Method(typeof(SteamNetworkService), "OnUpdate");
                MethodInfo replayTarget = AccessTools.Method(typeof(SteamNetworkService), "OnChatMessage_ReplayBroadcast");
                MethodInfo lobbyRowTarget = AccessTools.Method(typeof(LobbyRow), "Setup");
                if (enteredTarget == null) throw new MissingMethodException("SteamNetworkService.OnLobbyEntered");
                if (updateTarget == null) throw new MissingMethodException("SteamNetworkService.OnUpdate");
                if (replayTarget == null) throw new MissingMethodException("SteamNetworkService.OnChatMessage_ReplayBroadcast");
                if (lobbyRowTarget == null) throw new MissingMethodException("LobbyRow.Setup");
                harmony.Patch(enteredTarget, postfix: new HarmonyMethod(typeof(ModPresence), nameof(ModPresence.OnLobbyEnteredPostfix)));
                harmony.Patch(updateTarget, postfix: new HarmonyMethod(typeof(ModPresence), nameof(ModPresence.OnUpdatePostfix)));
                harmony.Patch(replayTarget, prefix: new HarmonyMethod(typeof(ModPresence), nameof(ModPresence.ReplayBroadcastPrefix)));
                harmony.Patch(lobbyRowTarget, postfix: new HarmonyMethod(typeof(LobbyBrowserTag), nameof(LobbyBrowserTag.SetupPostfix)));
            });
            ok += TryPatch(harmony, "report as vanilla client type", () =>
            {
                MethodInfo target = AccessTools.Method(typeof(ContentService), "get_ClientType");
                if (target == null) throw new MissingMethodException("ContentService.ClientType");
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(VanillaClientType), nameof(VanillaClientType.Postfix)));
            });
            ok += TryPatch(harmony, "lobby queue rate 1s -> 0.1s", () =>
            {
                MethodInfo target = AccessTools.Method(typeof(SteamNetworkService), "UpdateLobbyMessageQueue");
                if (target == null) throw new MissingMethodException("SteamNetworkService.UpdateLobbyMessageQueue");
                harmony.Patch(target, transpiler: new HarmonyMethod(typeof(QueueRate), nameof(QueueRate.Transpiler)));
                if (QueueRate.Replaced == 0) throw new Exception("no 1f interval found in UpdateLobbyMessageQueue");
            });
            Log.LogInfo($"{Name} {Version}: {ok} patch groups applied.");
        }

        private static int TryPatch(HarmonyLib.Harmony harmony, string what, Action apply)
        {
            try
            {
                apply();
                Log.LogInfo("Applied: " + what);
                return 1;
            }
            catch (Exception e)
            {
                Log.LogError($"FAILED to apply {what} (game updated?): {e}");
                return 0;
            }
        }

        private static void CheckBuild()
        {
            try
            {
#if MELON
                string root = Directory.GetParent(Application.dataPath)?.FullName ?? "";
                string path = Path.Combine(root, "version.txt");
#else
                string path = Path.Combine(Paths.GameRootPath, "version.txt");
#endif
                string text = File.Exists(path) ? File.ReadAllText(path) : "";
                string build = text.Replace("\r", "").Replace("\n", " ").Trim();
                Log.LogInfo("Game version: " + build);
                if (!text.Contains(TestedBuild))
                    Log.LogWarning($"This mod was written for {TestedBuild}; the game has changed. Check that the fixes are still needed.");
            }
            catch (Exception e)
            {
                Log.LogWarning("Could not read version.txt: " + e.Message);
            }
        }
    }

    internal static class BreakerFix
    {
        internal static readonly AccessTools.FieldRef<MechaActorController, List<MechaActController>> CacheRef =
            SafeFieldRef();

        private static AccessTools.FieldRef<MechaActorController, List<MechaActController>> SafeFieldRef()
        {
            try { return AccessTools.FieldRefAccess<MechaActorController, List<MechaActController>>("cachedPossibleBreakerActions"); }
            catch { return null; }
        }

        private static int suppressed;

        public static Exception Finalizer(Exception __exception, MechaActorController __instance, ref List<MechaActController> __result)
        {
            if (__exception == null) return null;
            if (!(__exception is NullReferenceException)) return __exception;

            List<MechaActController> cached = CacheRef(__instance) ?? new List<MechaActController>();
            __result = cached;

            if (suppressed++ < 20)
                Plugin.Log.LogInfo($"Suppressed breaker-check NullReferenceException (world state behind match state); actor {__instance.actorId}, {cached.Count} breakers cached.");
            return null;
        }
    }

    internal static class LogThrottle
    {
        internal static int Replaced;
        private const string Prefix = "Network error: Mismatched Connections (";
        private static float nextAllowed;
        private static int skipped;

        private static readonly MethodInfo DebugLog = AccessTools.Method(typeof(Debug), nameof(Debug.Log), new[] { typeof(object) });
        private static readonly MethodInfo ForceDisconnect = AccessTools.Method(typeof(NetworkService), nameof(NetworkService.ForceDisconnectPlayer));

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo replacement = AccessTools.Method(typeof(LogThrottle), nameof(ThrottledLog));
            MethodInfo healReplacement = AccessTools.Method(typeof(SyncHeal), nameof(SyncHeal.ForceDisconnectGuard));
            foreach (CodeInstruction ins in instructions)
            {
                if (ins.Calls(DebugLog))
                {
                    Replaced++;
                    yield return new CodeInstruction(OpCodes.Call, replacement).WithLabels(ins.labels).WithBlocks(ins.blocks);
                }
                else if (ins.Calls(ForceDisconnect))
                {

                    SyncHeal.Replaced++;
                    yield return new CodeInstruction(OpCodes.Call, healReplacement).WithLabels(ins.labels).WithBlocks(ins.blocks);
                }
                else
                {
                    yield return ins;
                }
            }
        }

        public static void ThrottledLog(object message)
        {
            if (message is string s && s.StartsWith(Prefix, StringComparison.Ordinal))
            {
                float now = Time.unscaledTime;
                if (now < nextAllowed)
                {
                    skipped++;
                    return;
                }
                nextAllowed = now + 1f;
                if (skipped > 0)
                {
                    s += $" [{skipped} repeats suppressed]";
                    skipped = 0;
                }
                Debug.Log(s);
                return;
            }
            Debug.Log(message);
        }
    }

    internal static class SyncHeal
    {
        internal static int Replaced;

        private static int healed;
        private static int alignedAlive;
        private static int passedThrough;

        public static void ForceDisconnectGuard(NetworkService service, ulong clientId)
        {
            try
            {
                Heal(service, clientId);
            }
            catch (Exception e)
            {

                Plugin.Log.LogWarning($"SyncHeal failed for client {clientId}: {e.Message}");
            }
        }

        private static void PassThrough(NetworkService service, ulong clientId, string why)
        {
            service.ForceDisconnectPlayer(clientId);
            if (passedThrough++ < 20)
                Plugin.Log.LogInfo($"SyncHeal: vanilla disconnect kept ({why}), client {clientId}.");
        }

        private static void Heal(NetworkService service, ulong clientId)
        {
            RJLobby lobby = service.GetCurrentLobby();
            MatchSession session = lobby?.GetCurrentMatchSession();
            if (lobby == null || lobby.fakeOfflineLobby || session?.matchConfig == null)
            {
                PassThrough(service, clientId, "no online match session");
                return;
            }

            NetworkPlayer victim = service.GetNetworkPlayer(new PlayerClientId(clientId));
            Hero hero = victim?.hero;
            if (hero == null || hero.controller == null)
            {
                PassThrough(service, clientId, "no hero to reason about");
                return;
            }

            MechaActor_RemotePlayerHero remote = hero.controller as MechaActor_RemotePlayerHero;
            if (remote == null)
            {

                PassThrough(service, clientId, "victim is not a remote-player hero");
                return;
            }

            TurnBasedGameController controller =
                Game.Gameplay?.GetController(GameplayService.GameControllerType.Game) as TurnBasedGameController;
            int actorId = controller != null ? controller.GetActorId(hero.controller) : hero.GetActorId();
            NetworkPlayer local = service.GetLocalNetworkPlayer();
            if (local == null || actorId < 0)
            {
                PassThrough(service, clientId, "no local network player / actor id");
                return;
            }

            if (local.abandonsWitnessed.TryGetValue(actorId, out int step))
            {

                int fixedCopies = 0;
                foreach (MatchConfigPlayer player in session.matchConfig.players)
                {
                    NetworkPlayer np = service.GetNetworkPlayer(player.pId);
                    if (np != null && !np.abandonsWitnessed.ContainsKey(actorId))
                    {
                        np.abandonsWitnessed[actorId] = step;
                        fixedCopies++;
                    }
                }
                if (healed++ < 20)
                    Plugin.Log.LogInfo($"SyncHeal: actor {actorId} already witnessed locally; aligned {fixedCopies} stale witness copies instead of disconnecting client {clientId}.");
                return;
            }

            remote.SetAbandoned();
            if (alignedAlive++ < 20)
                Plugin.Log.LogWarning($"SyncHeal: actor {actorId} alive locally but abandoned elsewhere; aligned locally via SetAbandoned instead of force-disconnecting client {clientId}.");
        }
    }

    internal static class AbandonFastPath
    {
        private static readonly MethodInfo BroadcastData =
            AccessTools.Method(typeof(SteamNetworkService), "BroadcastDataToLobby");
        private static readonly MethodInfo CompressDataMethod =
            AccessTools.Method(typeof(SteamNetworkService), "CompressData");

        private static int sent;
        private static int received;
        private static int failures;

        public static void Postfix(NetworkPlayer __instance, MechaActor_RemotePlayerHero abandonedPlayer)
        {
            try
            {
                if (abandonedPlayer == null || BroadcastData == null) return;
                SteamNetworkService service = Game.Network as SteamNetworkService;
                RJLobby lobby = Game.Network?.GetCurrentLobby();
                if (service == null || lobby == null || lobby.fakeOfflineLobby) return;

                int actorId = abandonedPlayer.GetActorId();
                if (actorId < 0) return;
                int step = __instance.abandonsWitnessed.TryGetValue(actorId, out int s) ? s : -1;
                ulong pid = Game.Network.GetLocalPlayerAccountId().steamId64;
                if (pid == 0) return;

                string compressed = (string)CompressDataMethod.Invoke(null, new object[] { $"MSF_ABANDON|{actorId}|{step}" });
                BroadcastData.Invoke(service, new object[] { "REPLAY_BC", compressed, true });
                if (sent++ < 20)
                    Plugin.Log.LogInfo($"AbandonFastPath: mirrored witness for actor {actorId} step {step} via lobby chat.");
            }
            catch (Exception e)
            {
                if (failures++ < 20) Plugin.Log.LogWarning($"AbandonFastPath send failed: {e.Message}");
            }
        }

        public static bool Prefix(SteamNetworkService __instance, Lobby lobby, Friend sender, string messageType, string message)
        {
            if (messageType != "ABANDON_FIX") return true;
            try
            {
                string[] parts = message.Split('|');
                if (parts.Length != 3) return false;
                if (!int.TryParse(parts[1], out int actorId) || !int.TryParse(parts[2], out int step)) return false;

                ulong senderId = (ulong)sender.Id;
                if (senderId == 0 || senderId == Game.Network.GetLocalPlayerAccountId().steamId64) return false;

                PlayerClientId clientId = Game.Network.GetPlayerClientId(PlatformAccountId.Steam(senderId));
                NetworkPlayer np = Game.Network.GetNetworkPlayer(clientId);
                if (np != null && !np.abandonsWitnessed.ContainsKey(actorId))
                {
                    np.abandonsWitnessed[actorId] = step;
                    if (received++ < 20)
                        Plugin.Log.LogInfo($"AbandonFastPath: witness for actor {actorId} step {step} applied from lobby chat.");
                }
            }
            catch (Exception e)
            {
                if (failures++ < 20) Plugin.Log.LogWarning($"AbandonFastPath receive failed: {e.Message}");
            }
            return false;
        }
    }

    internal static class StepFastPath
    {
        private static readonly MethodInfo CompressDataMethod =
            AccessTools.Method(typeof(SteamNetworkService), "CompressData");
        private static readonly MethodInfo DesyncCheckMethod =
            AccessTools.Method(typeof(SteamNetworkService), "DesyncCheck");

        private static CustomMessagingManager registeredOn;
        private static int sent;
        private static int received;
        private static int failures;

        public static void OnAwakePostfix(SteamNetworkService __instance)
        {
            EnsureRegistered();
        }

        internal static void EnsureRegistered()
        {
            try
            {
                CustomMessagingManager cmm = NetworkManager.Singleton?.CustomMessagingManager;
                if (cmm == null || ReferenceEquals(registeredOn, cmm)) return;
                cmm.RegisterNamedMessageHandler("MSF_STEP", OnStepMessage);
                cmm.RegisterNamedMessageHandler("MSF_STEP_RQ", OnStepRequest);
                registeredOn = cmm;
                Plugin.Log.LogInfo("StepFastPath: NGO step handlers registered.");
            }
            catch (Exception e)
            {
                if (failures++ < 20) Plugin.Log.LogWarning($"StepFastPath register failed: {e.Message}");
            }
        }

        public static void BroadcastPostfix(SteamNetworkService __instance, int stepNum, ReplayData.ReplayStep step)
        {
            EnsureRegistered();
            try
            {
                if (step == null || CompressDataMethod == null || !IsLocalBroadcaster()) return;
                NetworkManager nm = NetworkManager.Singleton;
                if (nm == null || !nm.IsListening || nm.CustomMessagingManager == null) return;

                List<ulong> targets = ModPresence.ClientIds();
                if (targets.Count == 0) return;
                string compressed = (string)CompressDataMethod.Invoke(null, new object[] { JsonConvert.SerializeObject(step) });
                string payload = stepNum + "|" + compressed;
                var writer = new FastBufferWriter(1300, Allocator.Temp);
                try
                {
                    writer.WriteValueSafe(payload);
                    nm.CustomMessagingManager.SendNamedMessage("MSF_STEP", targets, writer);
                }
                finally
                {
                    writer.Dispose();
                }
                if (sent++ < 20)
                    Plugin.Log.LogInfo($"StepFastPath: sent step {stepNum} via NGO ({payload.Length} chars).");
            }
            catch (Exception e)
            {
                if (failures++ < 20) Plugin.Log.LogWarning($"StepFastPath send failed: {e.Message}");
            }
        }

        private static bool IsAbandoned(PlatformAccountId pid)
        {
            Hero hero = Game.Network.GetHero(pid);
            MechaActor_RemotePlayerHero remote = hero?.controller as MechaActor_RemotePlayerHero;
            return remote != null && remote.IsAbandoned();
        }

        private static bool IsLocalBroadcaster()
        {
            RJLobby lobby = Game.Network?.GetCurrentLobby();
            MatchSession session = lobby?.GetCurrentMatchSession();
            if (lobby == null || session?.matchConfig == null) return false;
            PlatformAccountId local = Game.Network.GetLocalPlayerAccountId();
            foreach (MatchConfigPlayer player in session.matchConfig.players)
            {
                if (lobby.GetMemberState(player) > LobbyMemberState.LevelLoading && !IsAbandoned(player.pId))
                    return player.pId.Equals(local);
            }
            return false;
        }

        private static void RequestNextStep()
        {
            RJLobby lobby = Game.Network?.GetCurrentLobby();
            if (lobby == null) return;
            ReplayData.Replay spec = lobby.GetCurrentMatchSpectatorReplay();
            RJLobbyMember local = lobby.GetLocalPlayer();
            if (spec == null || local == null || local.state != LobbyMemberState.Spectating) return;

            int wanted = spec.steps.Count;
            for (int i = 0; i < spec.steps.Count; i++)
            {
                if (spec.steps[i] == null) { wanted = i; break; }
            }

            List<ulong> targets = ModPresence.ClientIds();
            if (targets.Count == 0)
            {
                Game.Network.RequestReplayStep(wanted);
                return;
            }
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || nm.CustomMessagingManager == null) return;
            var writer = new FastBufferWriter(64, Allocator.Temp);
            try
            {
                writer.WriteValueSafe(wanted.ToString());
                nm.CustomMessagingManager.SendNamedMessage("MSF_STEP_RQ", targets, writer);
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void OnStepRequest(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                reader.ReadValueSafe(out string payload);
                if (!int.TryParse(payload, out int stepNum)) return;
                TurnBasedGameController controller =
                    Game.Gameplay?.GetController(GameplayService.GameControllerType.Game) as TurnBasedGameController;
                ReplayData.Replay replay = controller?.matchController?.replay;
                if (replay != null && replay.steps?.Count > stepNum && replay.steps[stepNum] != null)
                    Game.Network.BroadcastReplayStep(stepNum, replay.steps[stepNum]);
            }
            catch (Exception e)
            {
                if (failures++ < 20) Plugin.Log.LogWarning($"StepFastPath request handler failed: {e.Message}");
            }
        }

        private static void OnStepMessage(ulong senderClientId, FastBufferReader reader)
        {
            try
            {
                reader.ReadValueSafe(out string payload);
                int sep = payload.IndexOf('|');
                if (sep < 0 || !int.TryParse(payload.Substring(0, sep), out int stepNum)) return;

                string json = SteamNetworkService.DecompressData(payload.Substring(sep + 1));
                ReplayData.ReplayStep step = JsonConvert.DeserializeObject<ReplayData.ReplayStep>(json);
                if (step == null) return;

                SteamNetworkService service = Game.Network as SteamNetworkService;
                if (service == null) return;

                bool fromSelf = NetworkManager.Singleton != null && senderClientId == NetworkManager.Singleton.LocalClientId;
                PlatformAccountId senderPid = Game.Network.GetAccountId(new PlayerClientId(senderClientId));
                if (!fromSelf && IsAbandoned(senderPid)) return;

                RJLobby lobby = Game.Network.GetCurrentLobby();
                if (lobby == null || lobby.fakeOfflineLobby) return;

                ReplayData.Replay spectatorReplay = lobby.GetCurrentMatchSpectatorReplay();
                if (spectatorReplay == null)
                {
                    if (!fromSelf) Game.Network.RequestReplayInit();
                    return;
                }

                TurnBasedGameController controller =
                    Game.Gameplay?.GetController(GameplayService.GameControllerType.Game) as TurnBasedGameController;

                RJLobbyMember localPlayer = lobby.GetLocalPlayer();
                if (localPlayer != null && localPlayer.state == LobbyMemberState.InGame)
                {
                    ReplayData.Replay mine = controller?.matchController?.replay;
                    if (mine != null && stepNum < mine.steps?.Count && mine.steps[stepNum] != null)
                    {
                        if (DesyncCheckMethod != null &&
                            !(bool)DesyncCheckMethod.Invoke(service, new object[] { step, mine.steps[stepNum] }))
                        {
                            Plugin.Log.LogError($"StepFastPath: Desync detected on step {stepNum}");
                            MatchSession session = lobby.GetCurrentMatchSession();
                            if (session != null && (session.desyncStep == -1 || session.desyncStep > stepNum))
                                session.desyncStep = stepNum;
                        }
                    }
                }

                if (stepNum >= spectatorReplay.steps.Count || spectatorReplay.steps[stepNum] == null)
                {
                    while (spectatorReplay.steps.Count <= stepNum)
                        spectatorReplay.steps.Add(null);
                    spectatorReplay.steps[stepNum] = step;
                    if (received++ < 20)
                        Plugin.Log.LogInfo($"StepFastPath: applied step {stepNum} from NGO fast path.");
                    if (!fromSelf) RequestNextStep();
                }
            }
            catch (Exception e)
            {
                if (failures++ < 20) Plugin.Log.LogWarning($"StepFastPath receive failed: {e.Message}");
            }
        }
    }

    internal static class ConnectRetry
    {
        private static readonly MethodInfo ConnectHostlessPeerMethod =
            AccessTools.Method(typeof(SteamNetworkService), "ConnectHostlessPeer");
        private static readonly MethodInfo SteamIdFromUlong =
            AccessTools.Method(typeof(SteamId), "op_Implicit", new[] { typeof(ulong) });

        private static float nextRetry;
        private static int attempts;

        public static void Postfix(NetworkService __instance, ref bool __result)
        {
            if (__result) return;
            StepFastPath.EnsureRegistered();
            float now = Time.unscaledTime;
            if (now < nextRetry) return;
            nextRetry = now + 0.4f;

            try
            {
                SteamNetworkService steam = __instance as SteamNetworkService;
                if (steam == null || ConnectHostlessPeerMethod == null || SteamIdFromUlong == null) return;

                List<MatchConfigPlayer> missing = __instance.GetNotConnectedPlayers();
                if (missing == null || missing.Count == 0) return;

                ulong localId = __instance.GetLocalPlayerAccountId().steamId64;
                if (localId == 0) return;

                int retried = 0;
                foreach (MatchConfigPlayer p in missing)
                {
                    ulong target = p.pId.steamId64;
                    if (target == 0 || target <= localId) continue;
                    object sid = SteamIdFromUlong.Invoke(null, new object[] { target });
                    ConnectHostlessPeerMethod.Invoke(steam, new object[] { sid });
                    retried++;
                    if (retried >= 6) break;
                }
                if (retried > 0 && attempts++ < 20)
                    Plugin.Log.LogInfo($"ConnectRetry: re-requested connections to {retried} missing peer(s) (targeted, no teardown).");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"ConnectRetry failed: {e.Message}");
            }
        }
    }

    internal static class ConnectScale
    {
        internal static MethodInfo FindOnConnecting()
        {
            foreach (Type iface in typeof(FacepunchTransport).GetInterfaces())
            {
                if (iface.Name != "ISocketManager") continue;
                InterfaceMapping map = typeof(FacepunchTransport).GetInterfaceMap(iface);
                for (int i = 0; i < map.InterfaceMethods.Length; i++)
                {
                    if (map.InterfaceMethods[i].Name == "OnConnecting") return map.TargetMethods[i];
                }
            }
            return typeof(FacepunchTransport).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .FirstOrDefault(m => m.Name.EndsWith("OnConnecting"));
        }

        private static readonly MethodInfo ConnectHostlessPeerMethod =
            AccessTools.Method(typeof(SteamNetworkService), "ConnectHostlessPeer");
        private static readonly MethodInfo SteamIdFromUlong =
            AccessTools.Method(typeof(SteamId), "op_Implicit", new[] { typeof(ulong) });

        private static int skippedDuplicates;
        private static int closedDuplicates;
        private static int staggeredBatches;

        private static FacepunchTransport Transport()
        {
            try { return NetworkManager.Singleton?.NetworkConfig?.NetworkTransport as FacepunchTransport; }
            catch { return null; }
        }

        private static bool IsActiveTo(FacepunchTransport transport, ulong steamId64)
        {
            if (transport == null || SteamIdFromUlong == null) return false;
            object sid = SteamIdFromUlong.Invoke(null, new object[] { steamId64 });
            string status = transport.GetConnectionStatus((SteamId)sid);
            return status == "Connecting" || status == "Connected";
        }

        public static bool ConnectHostlessPeerPrefix(SteamNetworkService __instance, SteamId steamId)
        {
            try
            {
                if (IsActiveTo(Transport(), (ulong)steamId))
                {
                    if (skippedDuplicates++ < 20)
                        Plugin.Log.LogInfo($"ConnectScale: already connecting/connected to {(ulong)steamId}, duplicate request skipped.");
                    return false;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"ConnectScale dedupe check failed: {e.Message}");
            }
            return true;
        }

        public static bool ConnectPeersPrefix(SteamNetworkService __instance)
        {
            try
            {
                RJLobby lobby = Game.Network?.GetCurrentLobby();
                if (lobby == null || lobby.fakeOfflineLobby) return true;
                if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsHostlessPeer) return true;
                MatchSession session = lobby.GetCurrentMatchSession();
                if (session?.matchConfig == null || ConnectHostlessPeerMethod == null || SteamIdFromUlong == null) return true;

                int started = 0;
                foreach (MatchConfigPlayer player in session.matchConfig.players)
                {
                    if (player.IsLocalPlayer()) continue;
                    object sid = SteamIdFromUlong.Invoke(null, new object[] { player.pId.steamId64 });
                    ConnectHostlessPeerMethod.Invoke(__instance, new object[] { sid });
                    started++;
                    if (started >= 6) break;
                }
                if (started > 0 && staggeredBatches++ < 20)
                    Plugin.Log.LogInfo($"ConnectScale: initiated first {started} peer connections; the rest are staggered by ConnectRetry.");
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"ConnectScale stagger failed, using vanilla ConnectPeers: {e.Message}");
                return true;
            }
        }

        public static bool OnConnectingPrefix(FacepunchTransport __instance, Connection connection, ConnectionInfo info)
        {
            try
            {
                ulong steamId64 = (ulong)info.Identity.SteamId;
                FieldInfo dictField = AccessTools.Field(typeof(FacepunchTransport), "inConnections");
                if (!(dictField?.GetValue(__instance) is IDictionary dict)) return true;

                foreach (DictionaryEntry entry in dict)
                {
                    object client = entry.Value;
                    if (client == null) continue;
                    Type clientType = client.GetType();
                    FieldInfo sidField = AccessTools.Field(clientType, "steamId");
                    FieldInfo connField = AccessTools.Field(clientType, "connection");
                    if (sidField == null || connField == null) continue;
                    if ((ulong)(SteamId)sidField.GetValue(client) != steamId64) continue;
                    if (!(connField.GetValue(client) is Connection existing)) continue;
                    string state = existing.QuickStatus().State.ToString();
                    if (state == "Connected" || state == "Connecting")
                    {
                        connection.Close();
                        if (closedDuplicates++ < 20)
                            Plugin.Log.LogInfo($"ConnectScale: closed duplicate inbound connection from {steamId64} (existing {existing.Id} is {state}).");
                        return false;
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"ConnectScale inbound dedupe failed: {e.Message}");
            }
            return true;
        }
    }

    internal static class ModPresence
    {
        internal static readonly HashSet<ulong> Peers = new HashSet<ulong>();

        private static readonly MethodInfo BroadcastData =
            AccessTools.Method(typeof(SteamNetworkService), "BroadcastDataToLobby");
        private static readonly MethodInfo CompressDataMethod =
            AccessTools.Method(typeof(SteamNetworkService), "CompressData");

        private static float nextHello;
        private static int failures;
        private static int received;

        internal static List<ulong> ClientIds()
        {
            List<ulong> ids = new List<ulong>();
            try
            {
                ulong localClient = NetworkManager.Singleton != null ? NetworkManager.Singleton.LocalClientId : 0;
                foreach (ulong pid in Peers)
                {
                    ulong cid = (ulong)Game.Network.GetPlayerClientId(PlatformAccountId.Steam(pid));
                    if (cid != 0 && cid != localClient && !ids.Contains(cid)) ids.Add(cid);
                }
            }
            catch (Exception e)
            {
                if (failures++ < 20) Plugin.Log.LogWarning($"ModPresence client id resolve failed: {e.Message}");
            }
            return ids;
        }

        internal static void SendHello()
        {
            try
            {
                SteamNetworkService service = Game.Network as SteamNetworkService;
                RJLobby lobby = Game.Network?.GetCurrentLobby();
                if (service == null || lobby == null || lobby.fakeOfflineLobby) return;
                if (BroadcastData == null || CompressDataMethod == null) return;
                string compressed = (string)CompressDataMethod.Invoke(null, new object[] { "MSF_HELLO|" + Plugin.Version });
                BroadcastData.Invoke(service, new object[] { "REPLAY_BC", compressed, true });
            }
            catch (Exception e)
            {
                if (failures++ < 20) Plugin.Log.LogWarning($"ModPresence hello failed: {e.Message}");
            }
        }

        public static void OnLobbyEnteredPostfix(SteamNetworkService __instance, Lobby lobby)
        {
            try { lobby.SetMemberData("msf", Plugin.Version); }
            catch (Exception e)
            {
                if (failures++ < 20) Plugin.Log.LogWarning($"ModPresence member data failed: {e.Message}");
            }
            SendHello();
        }

        public static void OnUpdatePostfix(SteamNetworkService __instance)
        {
            float now = Time.unscaledTime;
            if (now < nextHello) return;
            nextHello = now + 15f;
            SendHello();
        }

        public static bool ReplayBroadcastPrefix(SteamNetworkService __instance, Lobby lobby, Friend sender, string message)
        {
            try
            {
                string text = SteamNetworkService.DecompressData(message);
                if (text.StartsWith("MSF_HELLO|"))
                {
                    ulong senderId = (ulong)sender.Id;
                    if (senderId != 0 && senderId != Game.Network.GetLocalPlayerAccountId().steamId64 && Peers.Add(senderId))
                        Plugin.Log.LogInfo($"ModPresence: modded peer detected {senderId} ({text.Substring(10)}).");
                    return false;
                }
                if (text.StartsWith("MSF_ABANDON|"))
                {
                    string[] parts = text.Split('|');
                    if (parts.Length == 3 && int.TryParse(parts[1], out int actorId) && int.TryParse(parts[2], out int step))
                    {
                        ulong senderId = (ulong)sender.Id;
                        if (senderId != 0 && senderId != Game.Network.GetLocalPlayerAccountId().steamId64)
                        {
                            PlayerClientId clientId = Game.Network.GetPlayerClientId(PlatformAccountId.Steam(senderId));
                            NetworkPlayer np = Game.Network.GetNetworkPlayer(clientId);
                            if (np != null && !np.abandonsWitnessed.ContainsKey(actorId))
                            {
                                np.abandonsWitnessed[actorId] = step;
                                if (received++ < 20)
                                    Plugin.Log.LogInfo($"AbandonFastPath: witness for actor {actorId} step {step} applied from lobby chat.");
                            }
                        }
                    }
                    return false;
                }
            }
            catch { return true; }
            return true;
        }
    }

    internal static class LobbyBrowserTag
    {
        private static readonly MethodInfo GetSteamLobbyMethod =
            AccessTools.Method(typeof(SteamNetworkService), "GetSteamLobby");

        public static void SetupPostfix(LobbyRow __instance, RJLobby lobby)
        {
            try
            {
                if (lobby == null || GetSteamLobbyMethod == null) return;
                if (!(GetSteamLobbyMethod.Invoke(null, new object[] { lobby }) is Lobby steamLobby)) return;
                foreach (Friend member in steamLobby.Members)
                {
                    if (!string.IsNullOrEmpty(steamLobby.GetMemberData(member, "msf")))
                    {
                        if (__instance.roomStateLabel != null && !__instance.roomStateLabel.text.Contains("[msf]"))
                            __instance.roomStateLabel.text += " [msf]";
                        break;
                    }
                }
            }
            catch { }
        }
    }

    internal static class VanillaClientType
    {
        private static int reports;

        public static void Postfix(ref string __result)
        {
            __result = "default";
            if (reports++ < 5)
                Plugin.Log.LogInfo("VanillaClientType: reporting client type as default.");
        }
    }

    internal static class QueueRate
    {
        internal static int Replaced;

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            bool done = false;
            foreach (CodeInstruction ins in instructions)
            {
                if (!done && ins.opcode == OpCodes.Ldc_R4 && ins.operand is float f && f == 1f)
                {
                    ins.operand = 0.1f;
                    done = true;
                    Replaced++;
                }
                yield return ins;
            }
        }
    }
}
