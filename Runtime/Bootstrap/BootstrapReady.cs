using System;
using System.Collections.Generic;

using UnityEngine;

namespace Wagenheimer.UnityUtils
{
    /// <summary>
    /// How the game tells the <see cref="BootstrapEntry"/> that it is ready for the first content scene.
    /// Register what the game needs once, before the first scene (a <c>[RuntimeInitializeOnLoadMethod]</c> method is the
    /// usual place). The entry waits until every requirement returns true, or until the settings timeout.
    /// <code>
    /// [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    /// static void Register() => BootstrapReady.Require("main", () => Main.main != null &amp;&amp; Main.main.Started);
    /// </code>
    /// A game without requirements is ready as soon as the bootstrap scene has run its Awake and Start.
    /// </summary>
    public static class BootstrapReady
    {
        private static readonly Dictionary<string, Func<bool>> Requirements = new Dictionary<string, Func<bool>>();

        /// <summary>True once the entry has handed over to the first content scene.</summary>
        public static bool IsComplete { get; private set; }

        /// <summary>Raised once, when the entry finishes (also after a timeout).</summary>
        public static event Action Completed;

        /// <summary>Adds (or replaces) a named requirement. The name shows in the timeout error.</summary>
        public static void Require(string name, Func<bool> isReady)
        {
            if (string.IsNullOrEmpty(name) || isReady == null)
                return;

            Requirements[name] = isReady;
        }

        /// <summary>True when every registered requirement is satisfied.</summary>
        public static bool AllReady => Pending().Count == 0;

        /// <summary>Names of the requirements that are not satisfied yet.</summary>
        public static List<string> Pending()
        {
            var pending = new List<string>();
            foreach (var pair in Requirements)
            {
                try
                {
                    if (!pair.Value())
                        pending.Add(pair.Key);
                }
                catch (Exception exception)
                {
                    // A requirement that throws (for example a singleton that does not exist yet) is simply not ready.
                    Debug.LogWarning($"[Bootstrap] Requirement '{pair.Key}' threw {exception.GetType().Name}: {exception.Message}");
                    pending.Add(pair.Key);
                }
            }

            return pending;
        }

        internal static void MarkComplete()
        {
            if (IsComplete)
                return;

            IsComplete = true;
            Completed?.Invoke();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Requirements.Clear();
            IsComplete = false;
            Completed = null;
        }
    }
}
