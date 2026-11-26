// Counts hides per object, so features that hide the same renderer do not undo each other.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Trailer.Actors
{
    // Keeps the value from before the first hide and puts it back only when the last hide is released.
    internal sealed class SharedHide<T> where T : class
    {
        private sealed class Entry
        {
            public bool Original;
            public int Count;
        }

        private readonly Dictionary<T, Entry> _entries = new Dictionary<T, Entry>();
        private readonly Func<T, bool> _get;
        private readonly Action<T, bool> _set;

        public SharedHide(Func<T, bool> get, Action<T, bool> set)
        {
            _get = get;
            _set = set;
        }

        public int Count => _entries.Count;

        public void Hide(T item)
        {
            if (item == null)
            {
                return;
            }
            if (!_entries.TryGetValue(item, out Entry e))
            {
                e = new Entry { Original = _get(item) };
                _entries[item] = e;
            }
            e.Count++;
            _set(item, true);
        }

        public void Release(T item)
        {
            if (item == null || !_entries.TryGetValue(item, out Entry e))
            {
                return;
            }
            e.Count--;
            if (e.Count > 0)
            {
                return;
            }
            _entries.Remove(item);
            _set(item, e.Original);
        }

        // Drops an object without changing it, for objects whose owner resets them itself.
        public void Forget(T item)
        {
            if (item != null)
            {
                _entries.Remove(item);
            }
        }

        public void Clear() => _entries.Clear();
    }

    // The one shared counter for Renderer.forceRenderingOff on players and their weapons.
    internal static class RenderHide
    {
        public static readonly SharedHide<Renderer> Renderers = new SharedHide<Renderer>(
            r => r != null && r.forceRenderingOff,
            (r, off) =>
            {
                if (r != null)
                {
                    r.forceRenderingOff = off;
                }
            });
    }
}
