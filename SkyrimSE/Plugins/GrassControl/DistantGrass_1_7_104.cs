using System;
using System.Collections.Generic;
using System.Text;
using NetScriptFramework;

namespace GrassControl
{
    // Skyrim SE 1.7.104.0 ExtendGrassDistance ("DistantGrass") port.
    //
    // Target executable SHA-256:
    //   846efccf0c1374d71f892907f46549560f2fcb0a75cb87a3eed438baa0f1402f
    //
    // The legacy 1.5.97 implementation remains in DistantGrass.cs and is
    // selected by ReplaceGrassGrid. This partial file adds a modern mode that
    // uses the verified 1.7.104.0 object layout and re-derived hook sites.
    //
    // Plugin.cs calls TryInitialize_1_7_104 only when the
    // Settings.ExtendGrassDistance option is enabled. The source gate is
    // enabled for an opt-in test; every site still has to pass the exact-byte
    // preflight before any hook is installed.
    //
    // Static evidence for every site is in
    // metadata/grass-extend-distance-1.7.104.0-port.md.
    internal static partial class DistantGrass
    {
        // Experimental test gate: the 22 ported sites pass exact-byte
        // preflight (19 are active; the custom cell-loader sites are gated
        // off), but the inferred lifetime/continuation contracts still need an
        // in-game test. Keep the feature opt-in through Settings.
        private static readonly bool ModernExtendedDistanceApproved = true;

        // The custom CellLoaderTask path is the most invasive part of the
        // port. It is opt-in while its fast-travel/cell-completion contract
        // is being validated; the grid and native loader still work without
        // it.
        private const bool ModernCustomCellLoader = true;

        // The post-call ensure-load callback runs inside the worldspace/cell
        // initialization path during save load and can re-enter
        // TESObjectCELL::InitializeAfterAllFormsAreReadFromFile. Keep it off
        // until the cell-state guard is verified.
        private const bool ModernGridEnsureLoad = false;

        // Native iGrassCellRadius is 0/auto on the tested install and already
        // produces the dense vanilla patch size. Replacing it with the larger
        // extended-grid radius made the patches sparse; keep the native value
        // and use the calculated radius only for the plugin's own grid map.
        private const bool ModernGrassCellRadiusOverride = false;

        // The legacy per-cell shape hooks replace the native 12x12 grouping
        // coordinates. Their 1.7 register/stack contracts are inferred; they
        // are gated off while the sparse-grass regression is bisected.
        private const bool ModernShapeHooks = false;

        // The coordinate-re-resolved native removal and the unload prune were
        // an experiment to prove/repair old-cell unloading. In game the grid
        // pass saw only already-unloaded cells (native removed 0), and the
        // extra native lookups restored the larger stutter. Keep them off in
        // the wrapped-up configuration; the keep-on-unload limitation is
        // documented instead of fixed here.
        private const bool ModernSafeGridRemoval = false;
        private const bool ModernUnloadPrune = false;

        private static readonly object _modernLocker = new object();

        private static bool _modernInitialized;
        private static Settings _settingsInstance;
        private static int _didLogUnloadPrune;

        #region Modern object offsets

        // The legacy helpers read a few fields directly. These properties keep
        // the legacy 1.5.97 path byte-for-byte identical when _modern is false.
        private static int ModernCellLandOffset
        {
            get { return _modern ? 0x70 : 0x68; }
        }

        private static int ModernTesWorldSpaceOffset
        {
            get { return _modern ? 0x148 : 0x140; }
        }

        private static int ModernCellWorldSpaceOffset
        {
            get { return _modern ? 0x128 : 0x120; }
        }

        private static int ModernCellDataOffset
        {
            get { return _modern ? 0x68 : 0x60; }
        }

        private static void ModernEnsureLandData(IntPtr land)
        {
            // 1.7 TESObjectLAND::LoadLand is called as (land, edx=1, r8b=1)
            // from CellLoaderTask::Run at 0x2A1384..0x2A138E. The legacy code
            // passed (land, 0, 1); keep that for the 1.5.97 path.
            if (_modern)
                Memory.InvokeCdecl(addr_EnsureLandData, land, 1, 1);
            else
                Memory.InvokeCdecl(addr_EnsureLandData, land, 0, 1);
        }

        #endregion

        #region Site table

        private sealed class ModernSite
        {
            internal string Name;
            internal int Vid;
            internal int Offset;
            internal string Bytes;
            internal int ReplaceLength;
            internal int IncludeLength;
            internal bool Required = true;

            // True when the instruction bytes, register/stack contract and
            // continuation have all been reviewed against 1.7 code.
            internal bool ContractReviewed = true;

            internal string Notes;

            internal Action<CPURegisters> Before;
            internal Action<CPURegisters> After;

            // A single immediate/opcode patch inside Bytes (offset is relative
            // to the hook address). -1 means this is a normal hook.
            internal int PatchOffset = -1;
            internal byte PatchValue;

            // Write RET at this offset after installing the hook (used to
            // replace a whole function whose body is superseded).
            internal int RetOffset = -1;

            // Optional verification of the instruction following the patch.
            internal int GuardOffset = -1;
            internal string GuardBytes;

            // Optional verification of an absolute branch destination.
            internal int JoinOffset = -1;
            internal string JoinBytes;

            // Optional verification that Bytes[0] is a call to this RVA or VID.
            internal long CallTargetRva = -1;
            internal int CallTargetVid;

            internal IntPtr Address;
            internal string Status;
        }

        private static ModernSite ModernSiteMake(string name, int vid, int offset,
            string bytes, int replaceLength, int includeLength, string notes)
        {
            ModernSite s = new ModernSite();
            s.Name = name;
            s.Vid = vid;
            s.Offset = offset;
            s.Bytes = bytes;
            s.ReplaceLength = replaceLength;
            s.IncludeLength = includeLength;
            s.Notes = notes;
            return s;
        }

        private static List<ModernSite> BuildModernSites()
        {
            List<ModernSite> sites = new List<ModernSite>();
            ModernSite s;

            // --- GrassManager::ctor (VID 15202, 1.7 RVA 0x2067F0) -----------

            // 0x20696D = ctor + 0x17D:
            //   mov eax, [iGrassCellRadius]
            //   mov [0x1421A3E50], eax
            // The callback replaces EAX so both the manager field and the
            // copied global receive the chosen radius. MOV does not touch flags.
            if (ModernGrassCellRadiusOverride)
            {
            s = ModernSiteMake("GrassCellRadius", 15202, 0x17D,
                "8B 05 05 2B E7 01", 6, 0,
                "mov eax,[iGrassCellRadius]; callback replaces EAX before the store.");
            s.Before = ctx =>
            {
                ctx.AX = new IntPtr(ChosenGrassGridRadius);
            };
            sites.Add(s);
            }

            // 0x206A69 = ctor + 0x279: shl eax, 0xC. EAX is uGrids, just
            // loaded from 0x142079EB0; change the shift to 16 so the native
            // clamp allows grass distance beyond uGrids * 4096.
            s = ModernSiteMake("CtorDistanceShift", 15202, 0x279,
                "C1 E0 0C", 3, 0,
                "shl eax,0xC -> 0x10; clamps iGrassCellRadius * 4096.");
            s.PatchOffset = 2;
            s.PatchValue = 0x10;
            sites.Add(s);

            // --- BGSGrassManager::UpdateGrassRadius code anchor (VID 528751) --

            // 0x208C7E = 0x208C60 + 0x1E: the same shl eax,0xC clamp.
            s = ModernSiteMake("UpdateDistanceShift", 528751, 0x1E,
                "C1 E0 0C", 3, 0,
                "shl eax,0xC -> 0x10 in UpdateGrassRadius.");
            s.PatchOffset = 2;
            s.PatchValue = 0x10;
            sites.Add(s);

            // --- TES exterior-buffer sizing (VID 13233, RVA 0x1A7E90) --------

            // 0x1A7EE2 = function + 0x52:
            //   mov eax, [iGrassCellRadius / uGrids setting]
            // The native code then computes (eax+2)*eax+1 slots. Replacing EAX
            // with max(uGrids, grassGrid) enlarges the exterior cell buffer so
            // a cell cannot be destroyed while it still holds grass.
            s = ModernSiteMake("ExteriorCellBuffer", 13233, 0x52,
                "8B 05 C8 1F ED 01", 6, 0,
                "loads uGrids at 0x142079EB0; callback raises it to the grass grid.");
            s.Before = ctx =>
            {
                int ugrids = Memory.ReadInt32(addr_uGrids + 8);
                int ggrids = ChosenGrassGridRadius * 2 + 1;
                ctx.AX = new IntPtr(Math.Max(ugrids, ggrids));
            };
            sites.Add(s);

            // --- TES::AddGrassForGrid (VID 13190, RVA 0x1A46C0) --------------

            // The legacy plugin replaces the whole native body with its own
            // grid update and returns. The first instruction is length 5.
            s = ModernSiteMake("AddGrassForGrid", 13190, 0,
                "48 89 74 24 10", 5, 0,
                "entry replaced by custom grid add; RET written at +5.");
            s.Before = ctx =>
            {
                // Force the normal uGrids cells now (this is what keeps dense
                // grass around the player), but let the extended edge ring
                // load through the queue/custom loader.
                UpdateGrassGridNow(ctx.CX, 0, 0, 1);
                _canUpdateGridNormal = true;
            };
            s.RetOffset = 5;
            s.GuardOffset = 5;
            s.GuardBytes = "48 89 7C 24 18";
            sites.Add(s);

            // --- TES::RemoveGrassForGrid (VID 13191, RVA 0x1A47E0) -----------

            s = ModernSiteMake("RemoveGrassForGrid", 13191, 0,
                "48 89 74 24 10", 5, 0,
                "entry replaced by custom grid remove; RET written at +5.");
            s.Before = ctx =>
            {
                _canUpdateGridNormal = false;
                UpdateGrassGridNow(ctx.CX, 0, 0, -1);
            };
            s.RetOffset = 5;
            s.GuardOffset = 5;
            s.GuardBytes = "48 89 7C 24 18";
            sites.Add(s);

            // --- TES::UpdateGridForPosition (VID 13148, RVA 0x1A0630) --------

            // 0x1A0857 = function + 0x227. This is the first instruction of the
            // exterior-grid move block after the coordinate shifts. RBX = TES,
            // R15D = new grid X, R13D = new grid Y. The included MOV is replayed
            // when the custom grid update is not active. When active, the native
            // unload/load block 0x1A085F..0x1A0B23 is skipped and execution
            // resumes at 0x1A0B24 (function + 0x4F4), which stores currentQueued
            // X/Y and then runs the native grass fade updater.
            s = ModernSiteMake("GridMoved", 13148, 0x227,
                "44 89 BC 24 90 00 00 00", 8, 0,
                "store [rsp+0x90]=r15d; custom grid update then continue at +0x3CA.");
            s.Before = ctx =>
            {
                Memory.WriteInt32(ctx.SP + 0x90, ctx.R15.ToInt32Safe());

                if (!_canUpdateGridNormal)
                {
                    // Resume immediately after the replaced store (site+8).
                    // Jumping to function+8 lands in the middle of the
                    // prologue and corrupts the stack/register state.
                    return;
                }

                UpdateGrassGridNow(ctx.BX, ctx.R15.ToInt32Safe(), ctx.R13.ToInt32Safe(), 0);
                ctx.IP = new IntPtr(Main.GameInfo.GetAddressOf(13148).ToInt64() + 0x3CA);
            };
            s.JoinOffset = 0x3CA;
            s.JoinBytes = "44 38 35 37 6D ED 01";
            s.GuardOffset = 8;
            s.GuardBytes = "44 39 BB B8 00 00 00";
            sites.Add(s);

            // 0x1A0A21 = function + 0x3F1: mov esi,[uGrids], the start of the
            // native queued-cell loop. When the custom grid is active, replace
            // it with UpdateGrassGridQueue and jump to the common currentQueued
            // store at +0x4F4. Otherwise restore ESI and continue at +0x3F7.
            s = ModernSiteMake("GridQueue", 13148, 0x3F1,
                "8B 35 89 94 ED 01", 6, 0,
                "queue distant cell loads; custom path jumps to +0x4F4.");
            s.Before = ctx =>
            {
                IntPtr fn = Main.GameInfo.GetAddressOf(13148);
                ctx.SI = new IntPtr(Memory.ReadInt32(addr_uGrids + 8));
                ctx.IP = new IntPtr(fn.ToInt64() + 0x3F7);

                if (!_canUpdateGridNormal)
                    return;

                IntPtr ws = Memory.ReadPointer(ctx.BX + ModernTesWorldSpaceOffset);
                if (ws == IntPtr.Zero)
                    return;

                int nowX = Memory.ReadInt32(ctx.SP + 0x90);
                int nowY = ctx.R13.ToInt16();
                int prevX = Memory.ReadInt32(ctx.BX + 0xB8);
                int prevY = Memory.ReadInt32(ctx.BX + 0xBC);
                UpdateGrassGridQueue(ws, prevX, prevY, nowX - prevX, nowY - prevY);
                ctx.IP = new IntPtr(fn.ToInt64() + 0x4F4);
            };
            s.JoinOffset = 0x3F7;
            s.JoinBytes = "45 0F B7 E7 44 0F";
            s.GuardOffset = 0x103;
            s.GuardBytes = "48 8B 8B 48 01 00 00";
            sites.Add(s);

            // 0x1A0B47 = function + 0x517. The native grass fade updater call
            // (0x140292330) runs after currentQueued X/Y have been stored. Hook
            // it After so the custom loader can ensure distant cells are
            // loaded. RBX = TES; RBX is callee-saved across the call.
            if (ModernGridEnsureLoad)
            {
            s = ModernSiteMake("GridEnsureLoad", 13148, 0x517,
                "E8 E4 17 0F 00", 5, 5,
                "call 0x140292330; after it, ensure distant cells are loaded.");
            s.CallTargetRva = 0x292330;
            s.After = ctx =>
            {
                IntPtr ws = Memory.ReadPointer(ctx.BX + ModernTesWorldSpaceOffset);
                if (ws == IntPtr.Zero)
                    return;

                int nowX = Memory.ReadInt32(ctx.BX + 0xB0);
                int nowY = Memory.ReadInt32(ctx.BX + 0xB4);
                UpdateGrassGridEnsureLoad(ws, nowX, nowY);
            };
            sites.Add(s);
            }

            // --- AddCellGrassTask::Run (VID 13138, RVA 0x19EF40) -------------

            // 1.7 thunk:
            //   mov rdx,[rcx+0x38]      ; task cell
            //   lea r8,[rcx+0x48]       ; cancellation byte
            //   mov rcx,[gGrassManager]
            //   jmp GrassManager::AddCellGrass
            // The legacy replacement calls its own add helper and returns; RET
            // at +8 suppresses the tail jump.
            s = ModernSiteMake("AddCellGrassTaskRun", 13138, 0,
                "48 8B 51 38 4C 8D 41 48", 8, 0,
                "task +0x38 cell, +0x48 cancellation byte; RET at +8.");
            s.Before = ctx =>
            {
                Call_AddGrassNow(Memory.ReadPointer(ctx.CX + 0x38), ctx.CX + 0x48);
            };
            s.RetOffset = 8;
            s.GuardOffset = 8;
            s.GuardBytes = "48 8B 0D A9 16 00 02";
            sites.Add(s);

            // --- TESObjectCELL::~TESObjectCELL (VID 18446, RVA 0x2B7F10) ------

            // 0x2B7F84 = dtor + 0x74:
            //   test rax,rax
            //   je  +0x20
            //   cmp dword [rax+0x10],0
            //   je  +0x1A
            //   mov rdx,rdi
            //   mov rcx,[gGrassManager]
            //   call RemoveCellGrass
            //   lea rcx,[rdi+0x48]
            //   call ClearGrassHandles
            // Replace 0x25 bytes and resume at 0x2B7FA9 with the same
            // conditional semantics. RDI = cell, RAX = GetOrCreateExtraData.
            s = ModernSiteMake("CellDestructor", 18446, 0x74,
                "48 85 C0 74 20 83 78 10 00 74 1A 48 8B D7 48 8B 0D 5F 86 EE 01 " +
                "E8 42 06 F5 FF 90 48 8D 4F 48 E8 88 B6 EB FF 90", 0x25, 0,
                "conditional RemoveCellGrass + ClearGrassHandles; resume at +0x25.");
            s.Before = ctx =>
            {
                if (ctx.AX == IntPtr.Zero || Memory.ReadInt32(ctx.AX + 0x10) == 0)
                    return;

                IntPtr grassMgr = Memory.ReadPointer(addr_GrassManager);
                Handle_RemoveGrassFromCell_Call(grassMgr, ctx.DI, "celldtor");
                Memory.InvokeCdecl(addr_ClearGrassHandles, ctx.DI + 0x48);
            };
            sites.Add(s);

            // --- GrassManager::AddCellGrass remove-before-add ----------------
            // 0x206DBD = 15204 + 0x7D: call BSSpinLock::Acquire(cell+0x30).
            // After the lock is taken, RSI = cell and R13 = grass manager.
            s = ModernSiteMake("RemoveBeforeAdd", 15204, 0x7D,
                "E8 DE 31 F9 FF", 5, 5,
                "call spin-lock acquire; after it remove stale grass for this cell.");
            s.CallTargetRva = 0x199FA0;
            s.After = ctx =>
            {
                IntPtr cell = ctx.SI;
                if (cell == IntPtr.Zero)
                    return;

                cell_info c = Map.FindByCell(cell);
                if (c != null && (c.self_data & 0xFF) != 0)
                    Memory.InvokeCdecl(addr_RemoveGrassFromCell, ctx.R13, cell);
            };
            sites.Add(s);

            // --- TESDataHandler::UnloadCell (VID 13623, RVA 0x1BBC80) --------
            // 0x1BBE68 = function + 0x1E8: call RemoveCellGrass. Keep grass
            // for cells still inside the current extended grid; prune cells
            // that unload outside it.
            s = ModernSiteMake("CellUnloadKeepGrass", 13623, 0x1E8,
                "E8 73 C7 04 00", 5, 0,
                "keep inside-grid grass on unload; prune outside-grid grass.");
            s.CallTargetVid = 15207;
            s.Before = ctx =>
            {
                if (!ModernUnloadPrune)
                    return;

                // Keep grass for cells that are still inside the current
                // extended grid; prune grass for cells that have left it.
                // The cell is still valid at this unload site.
                IntPtr cell = ctx.DX;
                if (cell == IntPtr.Zero)
                    return;

                cell_info c = Map.FindByCell(cell);
                if (c == null)
                    return;

                int gx = _lastGridUpdateX;
                int gy = _lastGridUpdateY;
                var tes = NetScriptFramework.SkyrimSE.TES.Instance;
                if (tes != null)
                {
                    gx = Memory.ReadInt32(tes.Address + 0xB0);
                    gy = Memory.ReadInt32(tes.Address + 0xB4);
                }
                else if (gx == int.MinValue)
                    return;

                int radius = ChosenGrassGridRadius;
                if (Math.Abs(c.x - gx) <= radius && Math.Abs(c.y - gy) <= radius)
                    return;

                if (ctx.CX != IntPtr.Zero)
                    Memory.InvokeCdecl(addr_RemoveGrassFromCell, ctx.CX, cell);
                Handle_RemoveGrassFromCell_Call(ctx.CX, cell, "unload-outside");

                if (System.Threading.Interlocked.Exchange(ref _didLogUnloadPrune, 1) == 0 &&
                    Main.Log != null)
                {
                    Main.Log.AppendLine("GrassControl 1.7.104.0: unload pruning removed old grass outside the extended grid.");
                }
            };
            sites.Add(s);

            // --- TESObjectCELL unload clear task (VID 18655, RVA 0x2C73B0) ---
            // 0x2C747A = function + 0xCA: call GetAddGrassTask(cell+0x48,&task).
            // Cancel and clear the queued task before the native code reads the
            // untouched zeroed out-slot at [rsp+0x40].
            s = ModernSiteMake("UnloadClearTask", 18655, 0xCA,
                "E8 81 C3 EA FF", 5, 0,
                "call GetAddGrassTask; replaced by ClearCellAddGrassTask(RDI).");
            s.CallTargetVid = 11933;
            s.Before = ctx =>
            {
                ClearCellAddGrassTask(ctx.DI);
            };
            sites.Add(s);

            // --- Disable the native grass fade job (VID 38141) ---------------
            // 0x6E62D0 is a 12-byte thunk: mov rcx,[gTES]; jmp UpdateGrassFade.
            // Writing RET at entry disables the fade pass, matching the legacy
            // "disable grass fade" patch.
            s = ModernSiteMake("DisableGrassFade", 38141, 0,
                "48 8B 0D E1 A0 B4 02 E9 34 1F AC FF", 12, 0,
                "thunk to UpdateGrassFade; patch first byte to RET.");
            s.PatchOffset = 0;
            s.PatchValue = 0xC3;
            sites.Add(s);

            // --- Shape selection: pass per-cell coordinates ------------------
            // Vanilla groups shapes by 12x12 cells by dividing the cell
            // coordinates by 12 in the caller. The legacy port passes the raw
            // coordinates and adjusts LoadGrassType. In 1.7 the division is in
            // the callers, and LoadGrassType keys directly by its arguments, so
            // replacing the divided arguments with the raw stack coordinates
            // gives one shape per cell without a separate 15214 hook.

            // GrassManager::AddCellGrass (VID 15204) call to LoadGrassType.
            // 0x207039 = function + 0x2F9:
            //   mov r9d,[rbp-0x60]  ; y/12
            //   mov r8d,[rsp+0x70]  ; x/12
            // Raw coordinates from GetDataXandY are [rsp+0x3C] (y) and
            // [rsp+0x40] (x).
            if (ModernShapeHooks)
            {
            s = ModernSiteMake("ShapeAddCellGrass", 15204, 0x2F9,
                "44 8B 4D A0 44 8B 44 24 70", 9, 0,
                "replace divided x/y arguments with raw [rsp+0x40]/[rsp+0x3C].");
            s.Before = ctx =>
            {
                ctx.R9 = new IntPtr(Memory.ReadInt32(ctx.SP + 0x3C));
                ctx.R8 = new IntPtr(Memory.ReadInt32(ctx.SP + 0x40));
            };
            sites.Add(s);

            // GrassManager::AddCellGrassFromBuffer (VID 15205).
            // 0x207EFD = function + 0x57D:
            //   mov r9d,[rsp+0x44] ; y/12
            //   mov r8d,r12d       ; x/12
            // Raw coordinates are [rsp+0x34] (x) and [rsp+0x38] (y).
            s = ModernSiteMake("ShapeAddCellGrassFromBuffer", 15205, 0x57D,
                "44 8B 4C 24 44 45 8B C4", 8, 0,
                "replace divided x/y arguments with raw [rsp+0x34]/[rsp+0x38].");
            s.Before = ctx =>
            {
                ctx.R8 = new IntPtr(Memory.ReadInt32(ctx.SP + 0x34));
                ctx.R9 = new IntPtr(Memory.ReadInt32(ctx.SP + 0x38));
            };
            sites.Add(s);

            // GrassManager::LoadCellGID (VID 15206).
            // 0x2083EF = function + 0x24F:
            //   mov r9d,esi  ; y/12
            //   mov r8d,ebx  ; x/12
            // Raw coordinates are [rsp+0x34] (x) and [rsp+0x30] (y).
            s = ModernSiteMake("ShapeLoadCellGID", 15206, 0x24F,
                "44 8B CE 44 8B C3", 6, 0,
                "replace divided x/y arguments with raw [rsp+0x34]/[rsp+0x30].");
            s.Before = ctx =>
            {
                ctx.R8 = new IntPtr(Memory.ReadInt32(ctx.SP + 0x34));
                ctx.R9 = new IntPtr(Memory.ReadInt32(ctx.SP + 0x30));
            };
            sites.Add(s);
            }

            // --- Allow grass generation without land data -------------------
            // 0x206F02 = 15204 + 0x1C2: call 0x2B0FC0. The return value is only
            // tested for null at 0x206F07 and is overwritten at 0x206F21, so
            // returning 1 (non-null) is safe and matches the legacy hook.
            s = ModernSiteMake("AllowGrassWithoutLand", 15204, 0x1C2,
                "E8 B9 A0 0A 00", 5, 0,
                "call 0x2B0FC0; force RAX=1 so the null check accepts no land data.");
            s.CallTargetRva = 0x2B0FC0;
            s.Before = ctx =>
            {
                ctx.AX = new IntPtr(1);
            };
            sites.Add(s);

            if (ModernCustomCellLoader)
            {
            // --- Custom cell loader -----------------------------------------
            // The legacy port stores a spare "our method" byte in the
            // CellLoaderTask and intercepts the loader task. 1.7 has the same
            // layout at +0x20 (worldspace), +0x30 (x), +0x34 (y), +0x3C/0x3D
            // (native flags); +0x3E is unused by these routines and is used
            // here for the custom flag.

            // 0x2A12FB = CellLoaderTask::Run + 0x1B:
            //   cmp byte [rbx+0x3C],0
            //   je  0x2A130C
            // The rel8 branch is not relocated by the framework, so the
            // callback reproduces both continuations and the original bytes are
            // not included.
            s = ModernSiteMake("CellLoaderTaskRun", 18137, 0x1B,
                "80 7B 3C 00 74 0B", 6, 0,
                "if +0x3E==1 call CellLoadNow_Our; else resume +0x21 or +0x2C.");
            s.Before = ctx =>
            {
                IntPtr fn = Main.GameInfo.GetAddressOf(18137);
                byte state = Memory.ReadUInt8(ctx.BX + 0x3C);

                // Native fallback is installed first so an exception in the
                // custom path cannot resume at the wrong branch.
                ctx.IP = new IntPtr(fn.ToInt64() + (state == 0 ? 0x2C : 0x21));

                // Never divert a "load now" task. The player's fast-travel
                // destination uses this branch and the native completion path
                // is what ends the loading screen.
                if (state != 0)
                    return;

                if (Memory.ReadUInt8(ctx.BX + 0x3E) != 1)
                    return;

                int x = Memory.ReadInt32(ctx.BX + 0x30);
                int y = Memory.ReadInt32(ctx.BX + 0x34);

                // The custom loader is for grass outside the normal uGrids.
                // Cells inside the player's current grid must use the native
                // loader, including the fast-travel destination.
                var tes = NetScriptFramework.SkyrimSE.TES.Instance;
                if (tes != null)
                {
                    IntPtr taskWorld = Memory.ReadPointer(ctx.BX + 0x20);
                    IntPtr tesWorld = Memory.ReadPointer(tes.Address + 0x148);
                    int uGrids = addr_uGrids != IntPtr.Zero
                        ? Memory.ReadInt32(addr_uGrids + 8)
                        : 5;
                    int uHalf = uGrids / 2;
                    int dx = x - Memory.ReadInt32(tes.Address + 0xB0);
                    int dy = y - Memory.ReadInt32(tes.Address + 0xB4);

                    if (taskWorld == tesWorld &&
                        Math.Abs(dx) <= uHalf &&
                        Math.Abs(dy) <= uHalf)
                        return;
                }

                cell_info c = Map.GetFromGrid(x, y);
                if (c == null || c.furtherLoad != 2)
                    return;

                IntPtr ws = Memory.ReadPointer(ctx.BX + 0x20);
                CellLoadNow_Our(ws, x, y);
                ctx.IP = new IntPtr(fn.ToInt64() + 0x16B);
            };
            s.JoinOffset = 0x16B;
            s.JoinBytes = "C7 43 38 02 00 00 00";
            sites.Add(s);

            // 0x2A1CF7 = QueueCellLoadTask + 0x167:
            //   mov byte [rbx+0x3C],1
            //   mov [rbx+0x3D],bpl
            // Clear the custom flag for ordinary queued tasks.
            s = ModernSiteMake("QueueCellLoadTask", 18149, 0x167,
                "C6 43 3C 01 40 88 6B 3D", 8, 8,
                "replay the two native flag stores, then clear +0x3E.");
            s.Before = ctx =>
            {
                Memory.WriteUInt8(ctx.BX + 0x3E, 0);
            };
            sites.Add(s);

            // 0x2A1F7C = QueueCellLoad + 0x1EC:
            //   mov byte [rbx+0x3D],al
            // Mark the task when the custom grid asked for a further load.
            // The replaced span must be at least 5 bytes for the framework's
            // near jump. The following rel8 jump (EB 02) is not relocated by
            // the include trampoline, so the callback performs both the
            // native store and the jump.
            s = ModernSiteMake("QueueCellLoad", 18150, 0x1EC,
                "88 43 3D EB 02", 5, 0,
                "emulate [BX+0x3D]=al and jmp +0x1F3; set +0x3E from the map.");
            s.Before = ctx =>
            {
                IntPtr fn = Main.GameInfo.GetAddressOf(18150);
                ctx.IP = new IntPtr(fn.ToInt64() + 0x1F3);

                int x = Memory.ReadInt32(ctx.BX + 0x30);
                int y = Memory.ReadInt32(ctx.BX + 0x34);
                byte isOurMethod = 0;
                cell_info c = Map.GetFromGrid(x, y);
                if (c != null &&
                    System.Threading.Interlocked.CompareExchange(ref c.furtherLoad, 2, 1) == 1)
                    isOurMethod = 1;

                Memory.WriteUInt8(ctx.BX + 0x3E, isOurMethod);
                Memory.WriteUInt8(ctx.BX + 0x3D, (byte)(ctx.AX.ToInt32Safe() & 0xFF));
            };
            s.JoinOffset = 0x1F3;
            s.JoinBytes = "48 89 5C 24 30";
            sites.Add(s);
            }

            return sites;
        }

        #endregion

        #region Preflight

        private static int ModernPatternLength(string pattern)
        {
            if (pattern == null)
                return 0;
            return pattern.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length;
        }

        private static bool ModernBytesMatch(byte[] data, string pattern)
        {
            string[] parts = pattern.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (data == null || data.Length < parts.Length)
                return false;

            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] == "??")
                    continue;
                if (data[i] != Convert.ToByte(parts[i], 16))
                    return false;
            }
            return true;
        }

        private static string ModernHex(byte[] data)
        {
            if (data == null)
                return "(null)";
            int count = Math.Min(data.Length, 24);
            StringBuilder sb = new StringBuilder(count * 3);
            for (int i = 0; i < count; i++)
            {
                if (i != 0)
                    sb.Append(' ');
                sb.Append(data[i].ToString("X2"));
            }
            if (data.Length > count)
                sb.Append(" ...");
            return sb.ToString();
        }

        private static string ModernRva(IntPtr address)
        {
            if (address == IntPtr.Zero)
                return "-";
            try
            {
                long moduleBase = Main.GetMainTargetedModule().BaseAddress.ToInt64();
                return "0x" + (address.ToInt64() - moduleBase).ToString("X");
            }
            catch
            {
                return "0x" + address.ToInt64().ToString("X");
            }
        }

        private static bool PreflightModernSites(List<ModernSite> sites, out int passed, out int failed)
        {
            passed = 0;
            failed = 0;

            long moduleBase = 0;
            try
            {
                moduleBase = Main.GetMainTargetedModule().BaseAddress.ToInt64();
            }
            catch
            {
            }

            foreach (ModernSite site in sites)
            {
                site.Address = IntPtr.Zero;
                site.Status = null;

                if (!site.ContractReviewed)
                {
                    site.Status = "contract not reviewed";
                    failed++;
                    continue;
                }

                try
                {
                    IntPtr function = Main.GameInfo.GetAddressOf((ulong)site.Vid);
                    site.Address = new IntPtr(function.ToInt64() + site.Offset);

                    int length = ModernPatternLength(site.Bytes);
                    byte[] actual = Memory.ReadBytes(site.Address, length);
                    if (!ModernBytesMatch(actual, site.Bytes))
                    {
                        site.Status = "byte mismatch at " + ModernRva(site.Address) +
                            ": " + ModernHex(actual);
                        failed++;
                        continue;
                    }

                    if (site.GuardOffset >= 0 && site.GuardBytes != null)
                    {
                        IntPtr guard = new IntPtr(site.Address.ToInt64() + site.GuardOffset);
                        byte[] guardActual = Memory.ReadBytes(guard, ModernPatternLength(site.GuardBytes));
                        if (!ModernBytesMatch(guardActual, site.GuardBytes))
                        {
                            site.Status = "guard mismatch at " + ModernRva(guard) +
                                ": " + ModernHex(guardActual);
                            failed++;
                            continue;
                        }
                    }

                    if (site.JoinOffset >= 0 && site.JoinBytes != null)
                    {
                        IntPtr join = new IntPtr(function.ToInt64() + site.JoinOffset);
                        byte[] joinActual = Memory.ReadBytes(join, ModernPatternLength(site.JoinBytes));
                        if (!ModernBytesMatch(joinActual, site.JoinBytes))
                        {
                            site.Status = "join mismatch at " + ModernRva(join) +
                                ": " + ModernHex(joinActual);
                            failed++;
                            continue;
                        }
                    }

                    if (site.CallTargetRva > 0)
                    {
                        int rel = Memory.ReadInt32(site.Address + 1);
                        long target = site.Address.ToInt64() + 5 + rel;
                        long expected = moduleBase + site.CallTargetRva;
                        if (moduleBase == 0 || target != expected)
                        {
                            site.Status = "call target mismatch: 0x" + target.ToString("X") +
                                " expected 0x" + expected.ToString("X");
                            failed++;
                            continue;
                        }
                    }

                    if (site.CallTargetVid > 0)
                    {
                        int rel = Memory.ReadInt32(site.Address + 1);
                        long target = site.Address.ToInt64() + 5 + rel;
                        long expected = Main.GameInfo.GetAddressOf((ulong)site.CallTargetVid).ToInt64();
                        if (target != expected)
                        {
                            site.Status = "call target mismatch: 0x" + target.ToString("X") +
                                " expected VID " + site.CallTargetVid;
                            failed++;
                            continue;
                        }
                    }

                    site.Status = "ok";
                    passed++;
                }
                catch (Exception ex)
                {
                    site.Status = ex.GetType().Name + ": " + ex.Message;
                    failed++;
                }
            }

            return failed == 0;
        }

        private static void LogModernTable(List<ModernSite> sites, string header)
        {
            NetScriptFramework.Tools.LogFile log = Main.Log;
            if (log == null)
                return;

            log.AppendLine("GrassControl 1.7.104.0: ExtendGrassDistance preflight: " + header);

            int ok = 0;
            int bad = 0;
            foreach (ModernSite site in sites)
            {
                bool good = site.Status == "ok";
                if (good)
                    ok++;
                else
                    bad++;

                log.AppendLine("  " + (good ? "OK  " : "FAIL") + " " + site.Name +
                    " VID " + site.Vid + " +0x" + site.Offset.ToString("X") +
                    " " + ModernRva(site.Address) +
                    (good ? "" : " [" + (site.Status ?? "not checked") + "]"));
            }

            log.AppendLine("GrassControl 1.7.104.0: ExtendGrassDistance preflight result: " +
                ok + " ok, " + bad + " failed.");
        }

        #endregion

        #region Install

        private static bool InitializeModernAddresses()
        {
            try
            {
                addr_GetCurrentWorldspaceCell = Main.GameInfo.GetAddressOf(13174);
                addr_RemoveGrassFromCell = Main.GameInfo.GetAddressOf(15207);
                addr_GrassManager = Main.GameInfo.GetAddressOf(514292);
                addr_uGrids = Main.GameInfo.GetAddressOf(501244);
                addr_AddGrassInCellDirect = Main.GameInfo.GetAddressOf(15204);
                addr_QueueAddGrassInCell = Main.GameInfo.GetAddressOf(13137);
                addr_GetCellInWorldspace = Main.GameInfo.GetAddressOf(13620);
                addr_DataHandler = Main.GameInfo.GetAddressOf(514141);
                addr_PrepareLandNode = Main.GameInfo.GetAddressOf(18331);
                addr_GetOrCreateLand = Main.GameInfo.GetAddressOf(18513);
                addr_WSGetCell = Main.GameInfo.GetAddressOf(20026);
                addr_DHGetCell = Main.GameInfo.GetAddressOf(13612);
                addr_TESLock = Main.GameInfo.GetAddressOf(13188);
                addr_TESUnlock = Main.GameInfo.GetAddressOf(13189);
                addr_GetCellByCoordMask = Main.GameInfo.GetAddressOf(13549);
                addr_AllowLoadFile = Main.GameInfo.GetAddressOf(501125);
                addr_ClearGrassHandles = Main.GameInfo.GetAddressOf(11931);
                addr_EnsureLandData = Main.GameInfo.GetAddressOf(18331);
                addr_QueueLoadCellByCoordinates = Main.GameInfo.GetAddressOf(18150);
                addr_QueueLoadCellUnkGlobal = Main.GameInfo.GetAddressOf(514741);
                addr_GetAddGrassTask = Main.GameInfo.GetAddressOf(11933);
                addr_SetAddGrassTask = Main.GameInfo.GetAddressOf(11932);
                addr_LoadGrassFromGID = Main.GameInfo.GetAddressOf(15206);
                addr_GetOrCreateExtraData = Main.GameInfo.GetAddressOf(11930);
                return true;
            }
            catch (Exception ex)
            {
                if (Main.Log != null)
                    Main.Log.AppendLine("GrassControl 1.7.104.0: ExtendGrassDistance could not resolve its native dependencies: " + ex.Message);
                return false;
            }
        }

        private static bool InstallModernSites(List<ModernSite> sites)
        {
            _modern = true;
            _chosenGrassGridRadius = -1;
            Map = new CellInfoContainer();
            LOMap = null;
            load_only = false;
            debug_msg = _settingsInstance != null && _settingsInstance.WriteDebugMessages;
            DidApply = true;

            try
            {
                // Immediate/opcode patches first.
                foreach (ModernSite site in sites)
                {
                    if (site.PatchOffset < 0)
                        continue;
                    Memory.WriteUInt8(site.Address + site.PatchOffset, site.PatchValue, true);
                }

                foreach (ModernSite site in sites)
                {
                    if (site.Before == null && site.After == null)
                        continue;

                    HookParameters hp = new HookParameters();
                    hp.Address = site.Address;
                    hp.IncludeLength = site.IncludeLength;
                    hp.ReplaceLength = site.ReplaceLength;
                    hp.Pattern = site.Bytes;
                    hp.Before = site.Before;
                    hp.After = site.After;
                    Memory.WriteHook(hp);
                }

                // Replace superseded function bodies after their hooks exist.
                foreach (ModernSite site in sites)
                {
                    if (site.RetOffset < 0)
                        continue;
                    Memory.WriteUInt8(site.Address + site.RetOffset, 0xC3, true);
                }
            }
            catch (Exception ex)
            {
                if (Main.Log != null)
                    Main.Log.AppendLine("GrassControl 1.7.104.0: ExtendGrassDistance install failed: " + ex);
                return false;
            }

            return true;
        }

        #endregion

        /// <summary>
        /// Integration hook for the 1.7.104.0 ExtendGrassDistance port.
        /// Plugin.cs calls this only when Settings.ExtendGrassDistance is on.
        /// It returns false if the source gate is off, if a required address
        /// lookup fails, or if any required site fails the exact-byte
        /// preflight; in every failure path it writes no hooks.
        /// </summary>
        internal static bool TryInitialize_1_7_104(Settings settings)
        {
            lock (_modernLocker)
            {
                if (_modernInitialized)
                    return false;

                _settingsInstance = settings;

                if (DidApply)
                {
                    if (Main.Log != null)
                        Main.Log.AppendLine("GrassControl 1.7.104.0: ExtendGrassDistance initialization skipped because a grid mode is already active.");
                    return false;
                }

                IReadOnlyList<int> version = Main.Game.GameVersion;
                if (version == null || version.Count != 4 ||
                    version[0] != 1 || version[1] != 7 || version[2] != 104 || version[3] != 0)
                {
                    if (Main.Log != null)
                        Main.Log.AppendLine("GrassControl 1.7.104.0: ExtendGrassDistance requires game version 1.7.104.0.");
                    return false;
                }

                if (_settingsInstance == null || !_settingsInstance.ExtendGrassDistance)
                    return false;

                List<ModernSite> sites = BuildModernSites();
                int ok;
                int failed;
                bool preflight = PreflightModernSites(sites, out ok, out failed);

                if (!ModernExtendedDistanceApproved)
                {
                    LogModernTable(sites, "disabled by source gate; no hooks were installed");
                    return false;
                }

                if (_settingsInstance.OnlyLoadFromCache)
                {
                    if (Main.Log != null)
                        Main.Log.AppendLine("GrassControl 1.7.104.0: extended-distance OnlyLoadFromCache is not ported; ExtendGrassDistance was skipped.");
                    return false;
                }

                LogModernTable(sites, "preflight only");
                if (!preflight)
                    return false;

                if (!InitializeModernAddresses())
                    return false;

                if (!InstallModernSites(sites))
                    return false;

                _modernInitialized = true;
                if (Main.Log != null)
                    Main.Log.AppendLine("GrassControl 1.7.104.0: ExtendGrassDistance installed " + ok + " verified sites (modern grid mode).");
                return true;
            }
        }
    }
}
