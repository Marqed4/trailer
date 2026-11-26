using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

// Wraps Harmony patching and tracks which patches bound, so a missing game method only nerfs its own feature.
namespace Trailer.Core
{
    // One record per attempted patch, kept for diagnostics. Match log.
    internal sealed class PatchBinding
    {
        public string Id;
        public string Feature;
        public string Target;
        public bool Bound;
        public string Error;
    }

    // Never throws on a failed bind (stays chill), it logs a warning and marks the binding as unbound.
    internal static class PatchRegistry
    {
        private static Harmony _harmony;
        private static readonly List<PatchBinding> _bindings = new List<PatchBinding>();
        private static readonly Dictionary<string, PatchBinding> _byId = new Dictionary<string, PatchBinding>();

        public static IReadOnlyList<PatchBinding> Bindings => _bindings;

        public static void Init(string harmonyId)
        {
            _harmony = new Harmony(harmonyId);
        }

        public static bool Prefix(string id, string feature, Type type, string methodName, Type[] args, Type patchClass, string patchMethod)
            => Bind(id, feature, type, methodName, args, patchClass, patchMethod, isPrefix: true);

        public static bool Postfix(string id, string feature, Type type, string methodName, Type[] args, Type patchClass, string patchMethod)
            => Bind(id, feature, type, methodName, args, patchClass, patchMethod, isPrefix: false);

        // Shared by Prefix and Postfix; args == null means any overload. Free pick.
        private static bool Bind(string id, string feature, Type type, string methodName, Type[] args, Type patchClass, string patchMethod, bool isPrefix)
        {
            var binding = new PatchBinding
            {
                Id = id,
                Feature = feature,
                Target = $"{type?.FullName ?? "<missing type>"}.{methodName}({(args == null ? "*" : string.Join(", ", Array.ConvertAll(args, a => a.Name)))})"
            };
            _bindings.Add(binding);
            _byId[id] = binding;

            try
            {
                if (type == null)
                {
                    throw new MissingMemberException("type not found");
                }

                MethodInfo target = AccessTools.Method(type, methodName, args);
                if (target == null)
                {
                    throw new MissingMethodException(type.FullName, methodName);
                }

                MethodInfo patch = AccessTools.Method(patchClass, patchMethod);
                if (patch == null)
                {
                    throw new MissingMethodException(patchClass.FullName, patchMethod);
                }

                var harmonyMethod = new HarmonyMethod(patch);
                _harmony.Patch(target, prefix: isPrefix ? harmonyMethod : null, postfix: isPrefix ? null : harmonyMethod);
                binding.Bound = true;
                PhotoLog.Verbose($"Bound {id}: {binding.Target}");
            }
            catch (Exception ex)
            {
                binding.Bound = false;
                binding.Error = ex.GetType().Name + ": " + ex.Message;
                PhotoLog.Warn($"Patch {id} for feature '{feature}' unavailable. Target {binding.Target}. {binding.Error}");
            }

            return binding.Bound;
        }

        public static bool IsBound(string id)
        {
            return _byId.TryGetValue(id, out PatchBinding b) && b.Bound;
        }

        // Only removes this mod's patches, not other mods'. No TK.
        public static void UnpatchAll()
        {
            try
            {
                _harmony?.UnpatchSelf();
            }
            catch (Exception ex)
            {
                PhotoLog.Error("UnpatchSelf failed: " + ex);
            }
        }
    }
}
