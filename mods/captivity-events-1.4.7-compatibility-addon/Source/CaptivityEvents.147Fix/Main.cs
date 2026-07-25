using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;

namespace CaptivityEvents_147Fix
{
    public sealed class SubModule : MBSubModuleBase
    {
        internal const string HarmonyId = "com.sallvainian.captivityevents.147fix";
        private const string CaptivityEventsHarmonyId = "com.CE.captivityEvents";
        private const string CaptivityEventsSubModuleType = "CaptivityEvents.CESubModule";
        private const string CaptivityEventsCharacterPatchType =
            "CaptivityEvents.Patches.CEPatchCharacterObject";
        private const string CaptivityEventsMissionCategoryPatchType =
            "CaptivityEvents.Patches.CEPatchMissionGauntletCategoryLoadManager";
        private const string MissionCategoryLoadManagerType =
            "TaleWorlds.MountAndBlade.GauntletUI.Mission.MissionGauntletCategoryLoadManager";
        private const string CaptivityEventsSharedCallBackHelperType =
            "CaptivityEvents.Events.SharedCallBackHelper";
        private const string CaptivityEventsTexturePatchType =
            "CaptivityEvents.Patches.CEPatchEngineTexture";
        private const string EngineTextureType = "TaleWorlds.Engine.GauntletUI.EngineTexture";
        private const string EngineTextureReleaseMethod = "TaleWorlds.TwoDimension.ITexture.Release";

        // Captivity Events stamps this prefix onto a live CharacterObject.StringId to mark an
        // active custom dialogue scene, then blanks the StringId when the scene closes. The
        // original identity is never restored. See SharedCallBackHelper.ConsequenceCustomScene
        // (stamp) and CEPrisonerDialogue.ConversationCECustomScenesOnConsequence (blank).
        private const string CaptivityEventsSceneStringIdPrefix = "CECustomStringId_";
        private const string ObservedCharacterId = "1073743824";

        private static readonly object WarningLock = new object();
        private static readonly object MissionImageReloadLock = new object();
        private static readonly HashSet<string> ReportedCharacterProblems =
            new HashSet<string>(StringComparer.Ordinal);

        // Weak keys: a recorded identity must never keep an unregistered object alive.
        private static readonly ConditionalWeakTable<MBObjectBase, string> StampedObjectIdentities =
            new ConditionalWeakTable<MBObjectBase, string>();

        private static MethodInfo _captivityEventsInstanceGetter;
        private static MethodInfo _captivityEventsReloadImagesMethod;
        private static Mission _lastMissionWithLoadedImageCategories;
        private static PropertyInfo _engineTextureProperty;
        private static volatile bool _hasStampedIdentities;

        private Harmony _harmony;
        private bool _characterSafetyInstalled;
        private bool _missionImageSafetyInstalled;
        private bool _objectIdentitySafetyInstalled;
        private bool _textureReleaseSafetyInstalled;

        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            _harmony = new Harmony(HarmonyId);
        }

        protected override void OnBeforeInitialModuleScreenSetAsRoot()
        {
            base.OnBeforeInitialModuleScreenSetAsRoot();
            EnsureCharacterSafetyPatches("initial module screen");
            InstallMissionImageSafetyPatch();
            InstallObjectIdentitySafetyPatch();
            InstallTextureReleaseSafetyPatch();
        }

        public override void OnGameInitializationFinished(Game game)
        {
            base.OnGameInitializationFinished(game);
            if (!(game?.GameType is Campaign))
            {
                return;
            }

            EnsureCharacterSafetyPatches("campaign initialization");

            try
            {
                CharacterObject observed = CharacterObject.All.FirstOrDefault(
                    character => string.Equals(
                        character?.Id.ToString(),
                        ObservedCharacterId,
                        StringComparison.Ordinal));

                Log(observed == null
                    ? "Observed CharacterObject " + ObservedCharacterId +
                      " was not present in this campaign."
                    : "Observed CharacterObject resolved: " + DescribeCharacter(observed));
            }
            catch (Exception ex)
            {
                Log("WARNING: failed to resolve observed CharacterObject: " +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }

        protected override void OnSubModuleUnloaded()
        {
            _harmony?.UnpatchAll(HarmonyId);
            base.OnSubModuleUnloaded();
        }

        private void EnsureCharacterSafetyPatches(string stage)
        {
            Type cePatchType = AccessTools.TypeByName(CaptivityEventsCharacterPatchType);
            if (cePatchType == null)
            {
                Log("WARNING: Captivity Events CharacterObject patch type was not found.");
                return;
            }

            var contracts = new[]
            {
                new CharacterPatchContract(
                    "UpgradeTargets",
                    ResolveDeclaredGetter(
                        typeof(CharacterObject),
                        "UpgradeTargets",
                        typeof(CharacterObject[])),
                    AccessTools.Method(cePatchType, "UpgradeTargets"),
                    AccessTools.Method(typeof(SubModule), nameof(SafeUpgradeTargetsPostfix))),
                new CharacterPatchContract(
                    "Culture",
                    ResolveDeclaredGetter(
                        typeof(CharacterObject),
                        "Culture",
                        typeof(CultureObject)),
                    AccessTools.Method(cePatchType, "Culture"),
                    AccessTools.Method(typeof(SubModule), nameof(SafeCulturePostfix))),
                new CharacterPatchContract(
                    "FirstBattleEquipment",
                    ResolveDeclaredGetter(
                        typeof(CharacterObject),
                        "FirstBattleEquipment",
                        typeof(Equipment)),
                    AccessTools.Method(cePatchType, "FirstBattleEquipment"),
                    AccessTools.Method(typeof(SubModule), nameof(SafeFirstBattleEquipmentPostfix)))
            };

            bool firstInstallation = !_characterSafetyInstalled;
            if (contracts.Any(contract => !contract.IsValid) ||
                (firstInstallation && contracts.Any(contract =>
                    !HasExactCaptivityEventsPostfix(
                        contract.Target,
                        contract.CaptivityEventsPostfix))))
            {
                Log("WARNING: one or more Captivity Events CharacterObject contracts did not " +
                    "match the live Harmony table; no destructive fallback was changed.");
                return;
            }

            var removedOriginals = new List<CharacterPatchContract>();
            try
            {
                foreach (CharacterPatchContract contract in contracts)
                {
                    if (CountOwnedPostfix(contract.Target, CaptivityEventsHarmonyId) > 0)
                    {
                        _harmony.Unpatch(
                            contract.Target,
                            HarmonyPatchType.Postfix,
                            CaptivityEventsHarmonyId);
                        removedOriginals.Add(contract);
                    }
                }

                if (contracts.Any(contract =>
                    CountOwnedPostfix(contract.Target, CaptivityEventsHarmonyId) != 0))
                {
                    throw new InvalidOperationException(
                        "Captivity Events still owned a CharacterObject postfix after removal.");
                }

                foreach (CharacterPatchContract contract in contracts)
                {
                    int safePatchCount = CountExactPostfix(
                        contract.Target,
                        contract.SafePostfix,
                        HarmonyId);
                    if (safePatchCount > 1)
                    {
                        _harmony.Unpatch(contract.Target, contract.SafePostfix);
                        safePatchCount = 0;
                    }

                    if (safePatchCount == 0)
                    {
                        _harmony.Patch(
                            contract.Target,
                            postfix: new HarmonyMethod(contract.SafePostfix)
                            {
                                priority = Priority.Last
                            });
                    }
                }

                if (contracts.Any(contract =>
                    CountOwnedPostfix(contract.Target, CaptivityEventsHarmonyId) != 0 ||
                    CountExactPostfix(
                        contract.Target,
                        contract.SafePostfix,
                        HarmonyId) != 1))
                {
                    throw new InvalidOperationException(
                        "The verified CharacterObject patch state was not reached.");
                }

                _characterSafetyInstalled = true;
                Log(firstInstallation
                    ? "Replaced and verified 3/3 destructive CharacterObject fallbacks with safe diagnostics."
                    : "Verified CharacterObject safety patches during " + stage +
                      (removedOriginals.Count == 0
                          ? "."
                          : "; removed " + removedOriginals.Count +
                            " re-applied Captivity Events postfix(es)."));
            }
            catch (Exception ex)
            {
                foreach (CharacterPatchContract contract in removedOriginals)
                {
                    try
                    {
                        if (CountExactPostfix(
                                contract.Target,
                                contract.SafePostfix,
                                HarmonyId) == 0 &&
                            !HasExactCaptivityEventsPostfix(
                                contract.Target,
                                contract.CaptivityEventsPostfix))
                        {
                            new Harmony(CaptivityEventsHarmonyId).Patch(
                                contract.Target,
                                postfix: new HarmonyMethod(contract.CaptivityEventsPostfix));
                        }
                    }
                    catch
                    {
                        // Keep trying to restore the remaining original CE patches.
                    }
                }

                Log("ERROR: CharacterObject patch verification failed during " + stage +
                    "; attempted to preserve a working fallback for every getter. " +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void InstallMissionImageSafetyPatch()
        {
            if (_missionImageSafetyInstalled)
            {
                return;
            }

            Type cePatchType = AccessTools.TypeByName(CaptivityEventsMissionCategoryPatchType);
            Type targetType = AccessTools.TypeByName(MissionCategoryLoadManagerType);
            Type ceSubModuleType = AccessTools.TypeByName(CaptivityEventsSubModuleType);

            MethodInfo target = targetType == null
                ? null
                : AccessTools.Method(targetType, "LoadUnloadAllCategories", new[] { typeof(bool) });
            MethodInfo cePostfix = cePatchType == null
                ? null
                : AccessTools.Method(cePatchType, "LoadUnloadAllCategoriesPostfix", new[] { typeof(bool) });
            MethodInfo safePostfix = AccessTools.Method(
                typeof(SubModule), nameof(SafeLoadUnloadAllCategoriesPostfix));
            MethodInfo instanceGetter = ceSubModuleType == null
                ? null
                : ResolveDeclaredGetter(
                    ceSubModuleType,
                    "Instance",
                    ceSubModuleType);
            MethodInfo reloadImages = ceSubModuleType == null
                ? null
                : AccessTools.Method(ceSubModuleType, "ReloadImagesAgain", Type.EmptyTypes);

            bool contractMatches = target != null && target.ReturnType == typeof(void) &&
                                   cePostfix != null && cePostfix.ReturnType == typeof(void) &&
                                   safePostfix != null &&
                                   instanceGetter != null && instanceGetter.IsStatic &&
                                   ceSubModuleType.IsAssignableFrom(instanceGetter.ReturnType) &&
                                   reloadImages != null && !reloadImages.IsStatic &&
                                   reloadImages.ReturnType == typeof(void) &&
                                   HasExactCaptivityEventsPostfix(target, cePostfix);

            if (!contractMatches)
            {
                Log("WARNING: Captivity Events mission-image patch contract did not match; " +
                    "its original behavior was left unchanged.");
                return;
            }

            try
            {
                _captivityEventsInstanceGetter = instanceGetter;
                _captivityEventsReloadImagesMethod = reloadImages;
                _harmony.Unpatch(target, cePostfix);
                _harmony.Patch(
                    target,
                    postfix: new HarmonyMethod(safePostfix)
                    {
                        priority = Priority.Last
                    });
                _missionImageSafetyInstalled = true;
                Log("Replaced per-tick Captivity Events image reload with transition-based reload.");
            }
            catch (Exception ex)
            {
                try
                {
                    _harmony.Unpatch(target, safePostfix);
                    new Harmony(CaptivityEventsHarmonyId).Patch(
                        target,
                        postfix: new HarmonyMethod(cePostfix));
                }
                catch
                {
                    // Preserve the original exception while making a best effort to restore CE.
                }

                _captivityEventsInstanceGetter = null;
                _captivityEventsReloadImagesMethod = null;
                Log("ERROR: mission-image patch transaction failed; attempted to restore " +
                    "Captivity Events original. " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void InstallObjectIdentitySafetyPatch()
        {
            if (_objectIdentitySafetyInstalled)
            {
                return;
            }

            // MBObjectBase.StringId is set for every XML-defined object during load. Only take
            // that cost when the Captivity Events code that corrupts it is actually present.
            if (AccessTools.TypeByName(CaptivityEventsSharedCallBackHelperType) == null)
            {
                Log("WARNING: Captivity Events SharedCallBackHelper was not found; the " +
                    "object-identity guard was not installed.");
                return;
            }

            MethodInfo target = AccessTools.PropertySetter(typeof(MBObjectBase), "StringId");
            MethodInfo guard = AccessTools.Method(
                typeof(SubModule), nameof(PreserveStampedObjectIdentityPrefix));

            ParameterInfo[] parameters = target?.GetParameters();
            bool contractMatches = target != null &&
                                   !target.IsStatic &&
                                   target.ReturnType == typeof(void) &&
                                   parameters.Length == 1 &&
                                   parameters[0].ParameterType == typeof(string) &&
                                   guard != null;

            if (!contractMatches)
            {
                Log("WARNING: the MBObjectBase.StringId setter contract did not match; the " +
                    "object-identity guard was not installed.");
                return;
            }

            try
            {
                _harmony.Patch(
                    target,
                    prefix: new HarmonyMethod(guard)
                    {
                        priority = Priority.First
                    });
                _objectIdentitySafetyInstalled = true;
                Log("Installed object-identity guard: a Captivity Events dialogue scene stamp " +
                    "no longer erases a registered object's StringId.");
            }
            catch (Exception ex)
            {
                Log("ERROR: failed to install the object-identity guard; Captivity Events' " +
                    "original behavior is unchanged. " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void InstallTextureReleaseSafetyPatch()
        {
            if (_textureReleaseSafetyInstalled)
            {
                return;
            }

            Type cePatchType = AccessTools.TypeByName(CaptivityEventsTexturePatchType);
            Type engineTextureType = AccessTools.TypeByName(EngineTextureType);

            MethodInfo target = engineTextureType == null
                ? null
                : AccessTools.Method(engineTextureType, EngineTextureReleaseMethod, Type.EmptyTypes);
            MethodInfo cePrefix = cePatchType == null
                ? null
                : AccessTools.Method(cePatchType, "ITextureReleasePrefix");
            MethodInfo safePrefix = AccessTools.Method(
                typeof(SubModule), nameof(SafeEngineTextureReleasePrefix));
            PropertyInfo textureProperty = engineTextureType?.GetProperty(
                "Texture",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);

            bool contractMatches = target != null && target.ReturnType == typeof(void) &&
                                   cePrefix != null && cePrefix.ReturnType == typeof(bool) &&
                                   safePrefix != null &&
                                   textureProperty != null &&
                                   textureProperty.GetGetMethod(nonPublic: true) != null &&
                                   HasExactCaptivityEventsPrefix(target, cePrefix);

            if (!contractMatches)
            {
                Log("WARNING: the Captivity Events EngineTexture.Release patch contract did not " +
                    "match; its original behavior was left unchanged.");
                return;
            }

            try
            {
                _engineTextureProperty = textureProperty;
                _harmony.Unpatch(target, cePrefix);
                _harmony.Patch(
                    target,
                    prefix: new HarmonyMethod(safePrefix)
                    {
                        priority = Priority.First
                    });
                _textureReleaseSafetyInstalled = true;
                Log("Replaced the inert Captivity Events texture-release guard with one that " +
                    "reads the public EngineTexture.Texture property.");
            }
            catch (Exception ex)
            {
                try
                {
                    _harmony.Unpatch(target, safePrefix);
                    new Harmony(CaptivityEventsHarmonyId).Patch(
                        target,
                        prefix: new HarmonyMethod(cePrefix));
                }
                catch
                {
                    // Preserve the original exception while making a best effort to restore CE.
                }

                _engineTextureProperty = null;
                Log("ERROR: texture-release patch transaction failed; attempted to restore " +
                    "Captivity Events' original. " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        // Captivity Events overwrites a live CharacterObject's StringId with a scene marker and
        // then assigns "" when the scene closes, permanently destroying that object's identity.
        // MBObjectManager still keys its registration dictionary on the original value, so the
        // object and the manager disagree from that point on, including across a save.
        [HarmonyPriority(Priority.First)]
        private static void PreserveStampedObjectIdentityPrefix(
            MBObjectBase __instance,
            ref string value)
        {
            if (__instance == null)
            {
                return;
            }

            try
            {
                if (value != null && value.StartsWith(
                        CaptivityEventsSceneStringIdPrefix,
                        StringComparison.Ordinal))
                {
                    string current = __instance.StringId;
                    if (!string.IsNullOrEmpty(current) &&
                        !current.StartsWith(
                            CaptivityEventsSceneStringIdPrefix,
                            StringComparison.Ordinal))
                    {
                        StampedObjectIdentities.Remove(__instance);
                        StampedObjectIdentities.Add(__instance, current);
                        _hasStampedIdentities = true;
                    }

                    return;
                }

                // Fast path: before any scene stamp exists there is nothing to restore, and this
                // setter runs once per object during XML load.
                if (!_hasStampedIdentities)
                {
                    return;
                }

                if (!string.IsNullOrEmpty(value))
                {
                    // A deliberate rename to a real id supersedes any recorded identity.
                    StampedObjectIdentities.Remove(__instance);
                    return;
                }

                if (StampedObjectIdentities.TryGetValue(__instance, out string original))
                {
                    StampedObjectIdentities.Remove(__instance);
                    value = original;
                    Log("Restored StringId '" + original + "' on a Captivity Events dialogue " +
                        "character instead of blanking it.");
                }
            }
            catch (Exception ex)
            {
                Log("WARNING: the object-identity guard failed safely: " +
                    ex.GetType().Name + ": " + ex.Message);
            }
        }

        // EngineTexture.ITexture.Release() calls Texture.ReleaseImmediately() and then nulls
        // Texture, so a second release throws. Captivity Events tried to guard this but looked
        // for a non-public *field* named "Texture" when it is a public auto-property, so its
        // guard resolved to null and never ran.
        [HarmonyPriority(Priority.First)]
        private static bool SafeEngineTextureReleasePrefix(object __instance)
        {
            PropertyInfo property = _engineTextureProperty;
            if (property == null || __instance == null)
            {
                return true;
            }

            try
            {
                return property.GetValue(__instance) != null;
            }
            catch (Exception ex)
            {
                Log("WARNING: the texture-release guard failed safely: " +
                    ex.GetType().Name + ": " + ex.Message);
                return true;
            }
        }

        private static bool HasExactCaptivityEventsPrefix(MethodInfo target, MethodInfo patch)
        {
            Patches patchInfo = Harmony.GetPatchInfo(target);
            return patchInfo?.Prefixes.Any(entry =>
                string.Equals(entry.owner, CaptivityEventsHarmonyId, StringComparison.Ordinal) &&
                entry.PatchMethod == patch) == true;
        }

        private static MethodInfo ResolveDeclaredGetter(
            Type declaringType,
            string propertyName,
            Type returnType)
        {
            MethodInfo[] matches = declaringType
                .GetMethods(
                    BindingFlags.Instance |
                    BindingFlags.Static |
                    BindingFlags.Public |
                    BindingFlags.NonPublic |
                    BindingFlags.DeclaredOnly)
                .Where(method =>
                    string.Equals(
                        method.Name,
                        "get_" + propertyName,
                        StringComparison.Ordinal) &&
                    method.ReturnType == returnType &&
                    method.GetParameters().Length == 0)
                .ToArray();

            return matches.Length == 1 ? matches[0] : null;
        }

        private static bool HasExactCaptivityEventsPostfix(MethodInfo target, MethodInfo patch)
        {
            return CountExactPostfix(target, patch, CaptivityEventsHarmonyId) > 0;
        }

        private static int CountExactPostfix(
            MethodInfo target,
            MethodInfo patch,
            string owner)
        {
            Patches patchInfo = Harmony.GetPatchInfo(target);
            return patchInfo?.Postfixes.Count(entry =>
                string.Equals(entry.owner, owner, StringComparison.Ordinal) &&
                entry.PatchMethod == patch) ?? 0;
        }

        private static int CountOwnedPostfix(MethodInfo target, string owner)
        {
            Patches patchInfo = Harmony.GetPatchInfo(target);
            return patchInfo?.Postfixes.Count(entry =>
                string.Equals(entry.owner, owner, StringComparison.Ordinal)) ?? 0;
        }

        [HarmonyPriority(Priority.Last)]
        private static void SafeUpgradeTargetsPostfix(
            CharacterObject __instance,
            ref CharacterObject[] __result)
        {
            if (__result != null)
            {
                return;
            }

            ReportCharacterProblem("UpgradeTargets", __instance);
            __result = Array.Empty<CharacterObject>();
        }

        [HarmonyPriority(Priority.Last)]
        private static void SafeCulturePostfix(
            CharacterObject __instance,
            ref CultureObject __result)
        {
            if (__result != null)
            {
                return;
            }

            ReportCharacterProblem("Culture", __instance);
            try
            {
                __result = MBObjectManager.Instance?.GetObject<CultureObject>("empire");
            }
            catch
            {
                __result = null;
            }

            if (__result == null)
            {
                __result = new CultureObject();
            }
        }

        [HarmonyPriority(Priority.Last)]
        private static void SafeFirstBattleEquipmentPostfix(
            CharacterObject __instance,
            ref Equipment __result)
        {
            if (__result != null)
            {
                return;
            }

            ReportCharacterProblem("FirstBattleEquipment", __instance);
            __result = new Equipment(Equipment.EquipmentType.Battle);
        }

        [HarmonyPriority(Priority.Last)]
        private static void SafeLoadUnloadAllCategoriesPostfix(bool load)
        {
            try
            {
                Mission mission = Mission.Current;
                bool shouldReload = false;

                lock (MissionImageReloadLock)
                {
                    if (!load || mission == null)
                    {
                        _lastMissionWithLoadedImageCategories = null;
                        return;
                    }

                    if (!ReferenceEquals(_lastMissionWithLoadedImageCategories, mission))
                    {
                        _lastMissionWithLoadedImageCategories = mission;
                        shouldReload = true;
                    }
                }

                if (!shouldReload)
                {
                    return;
                }

                object ceInstance = _captivityEventsInstanceGetter?.Invoke(null, null);
                if (ceInstance == null || _captivityEventsReloadImagesMethod == null)
                {
                    Log("WARNING: skipped Captivity Events image restoration because its " +
                        "submodule instance was unavailable.");
                    return;
                }

                _captivityEventsReloadImagesMethod.Invoke(ceInstance, null);
                Log("Restored Captivity Events images once for a mission/category-load transition.");
            }
            catch (Exception ex)
            {
                lock (MissionImageReloadLock)
                {
                    _lastMissionWithLoadedImageCategories = null;
                }

                Exception cause = ex is TargetInvocationException invocation &&
                                  invocation.InnerException != null
                    ? invocation.InnerException
                    : ex;
                Log("WARNING: Captivity Events image restoration failed safely: " +
                    cause.GetType().Name + ": " + cause.Message);
            }
        }

        private static void ReportCharacterProblem(string propertyName, CharacterObject character)
        {
            string identity = DescribeCharacter(character);
            string key = propertyName + ":" + SafeValue(() => character?.Id.ToString());

            lock (WarningLock)
            {
                if (!ReportedCharacterProblems.Add(key))
                {
                    return;
                }
            }

            Log("SAFE FALLBACK: null CharacterObject." + propertyName + "; " + identity);
        }

        private static string DescribeCharacter(CharacterObject character)
        {
            if (character == null)
            {
                return "character=<null>";
            }

            return "id=" + SafeValue(() => character.Id.ToString()) +
                   ", stringId=" + SafeValue(() => character.StringId) +
                   ", name=" + SafeValue(() => character.Name?.ToString()) +
                   ", isHero=" + SafeValue(() => character.IsHero.ToString()) +
                   ", hero=" + SafeValue(() => character.HeroObject?.Name?.ToString()) +
                   ", isPlayer=" + SafeValue(() => character.IsPlayerCharacter.ToString());
        }

        private static string SafeValue(Func<string> valueFactory)
        {
            try
            {
                string value = valueFactory();
                return string.IsNullOrWhiteSpace(value) ? "<none>" : value;
            }
            catch (Exception ex)
            {
                return "<error:" + ex.GetType().Name + ">";
            }
        }

        private static void Log(string message)
        {
            try
            {
                Debug.Print("[CaptivityEvents.147Fix] " + message);
            }
            catch
            {
                // Diagnostics must never prevent the game from loading.
            }
        }

        private sealed class CharacterPatchContract
        {
            internal CharacterPatchContract(
                string name,
                MethodInfo target,
                MethodInfo captivityEventsPostfix,
                MethodInfo safePostfix)
            {
                Name = name;
                Target = target;
                CaptivityEventsPostfix = captivityEventsPostfix;
                SafePostfix = safePostfix;
            }

            internal string Name { get; }
            internal MethodInfo Target { get; }
            internal MethodInfo CaptivityEventsPostfix { get; }
            internal MethodInfo SafePostfix { get; }

            internal bool IsValid => Target != null &&
                                     CaptivityEventsPostfix != null &&
                                     SafePostfix != null;
        }
    }
}
