using System;
using NetScriptFramework;
using NetScriptFramework.SkyrimSE;

namespace GamePlayTweaks.Tools
{
    internal static class ActorState
    {
        internal static bool IsInCombat(Actor actor)
        {
            if (actor == null)
                return false;

            bool modern = NetScriptFramework.Main.Game.GameVersion[1] >= 7;
            if (!modern)
            {
                return actor.IsInCombat;
            }

            // The 1.7.104.0 native IsInCombat binding calls this Actor vtable slot.
            // The old Papyrus VID uses a different calling convention.
            IntPtr vtable = Memory.ReadPointer(actor.Address);
            IntPtr method = Memory.ReadPointer(vtable + 0x718);
            return Memory.InvokeCdecl(method, actor.Address).ToBool();
        }
    }
}
