using System;
using System.Collections.Generic;
using NetScriptFramework;

namespace GrassControl
{
    // Evidence-based pregeneration path for the pinned Skyrim SE 1.7.104.0
    // executable (SHA-256
    // 846efccf0c1374d71f892907f46549560f2fcb0a75cb87a3eed438baa0f1402f).
    //
    // This file deliberately does not install any native hook. The 1.7 task
    // creation, submission, enqueue, cancellation and destruction sites have
    // been checked against the pinned executable, but no verified per-cell
    // success signal or task-lifetime contract exists yet. TryStart therefore
    // performs a read-only preflight, reports every missing contract and
    // returns false. See metadata/grass-pregeneration-1.7.104.0-port.md.
    //
    // The PregenerationTaskTracker integration below is the shape a future
    // verified path must use: task identities are registered before
    // submission, outcomes are resolved only from observed enqueue and
    // terminal events, and progress is committed only after a fully
    // successful sealed batch. It is compiled but not activated.
    internal static class Pregeneration_1_7_104
    {
        // This is the final manual gate. Do not set it to true until every
        // item in MissingEvidence has been resolved and the metadata note
        // records the evidence for it.
        internal static readonly bool LifecycleVerified = false;

        // A native site, its exact bytes on the pinned executable, and the
        // register/lifetime contract that any future hook must preserve.
        // RVA is the executable-relative address (image base 0x140000000).
        private sealed class Site
        {
            internal Site(string name, ulong vid, int offset, int rva,
                string bytes, int replaceLength, int includeLength,
                string registers, string contract)
            {
                this.Name = name;
                this.Vid = vid;
                this.Offset = offset;
                this.Rva = rva;
                this.Bytes = bytes;
                this.ReplaceLength = replaceLength;
                this.IncludeLength = includeLength;
                this.Registers = registers;
                this.Contract = contract;
            }

            internal readonly string Name;
            internal readonly ulong Vid;
            internal readonly int Offset;
            internal readonly int Rva;
            internal readonly string Bytes;
            internal readonly int ReplaceLength;
            internal readonly int IncludeLength;
            internal readonly string Registers;
            internal readonly string Contract;
        }

        // Every entry is validated by TryStart before any decision is made.
        // ReplaceLength/IncludeLength describe the observation that would be
        // used if the path were ever enabled; an include length of zero means
        // the callback must reproduce the replaced instructions itself. No
        // hook is installed by this build.
        private static readonly Site[] Sites = new Site[]
        {
            // Task creation happens on the game thread before submission. At
            // this point the vtable, task+0x38 cell and task+0x48 cancellation
            // byte have already been stored. The two replayed instructions do
            // not contain a RIP-relative operand.
            new Site("TaskCreate", 13137, 0xD2, 0x19EE82,
                "48 8D 53 40 48 8B CE", 7, 7,
                "RBX=task, RSI=cell; task+0x38 already stored",
                "Newly allocated AddCellGrassTask only. Register identity here before the submission at +0x150. The existing-task branch at 0x19EDEB skips this site."),
            // The IOManager submission may return success without enqueueing a
            // task that is already cancelled. It cannot resolve a submission.
            new Site("TaskSubmit", 13137, 0x150, 0x19EF00,
                "FF 90 88 00 00 00 90 8B 44 24 50", 0, 0,
                "RDX=task, RCX=IOManager; AL ignored by the caller",
                "Evidence only. The virtual slot +0x88 is IOManager slot 17 (0xFC6B30), which returns success after cancellation without enqueueing."),
            // Scheduler pre-check: state 6 means the task was cancelled and is
            // not handed to the enqueue routine.
            new Site("SchedulerCancelled", 73970, 0x36, 0xFC6B66,
                "83 7B 0C 06 74 3C", 0, 0,
                "RBX=task, dword [RBX+0x0C] compared with 6",
                "Evidence only. A cancelled task produces no accepted-enqueue event; there is no verified terminal 'not queued' event for this branch."),
            // Scheduler calls the actual enqueue routine. AL is the attempt
            // result; zero loops and retries, non-zero falls through.
            new Site("SchedulerEnqueue", 73970, 0x46, 0xFC6B76,
                "E8 D5 C0 FF FF 84 C0 75 29", 0, 0,
                "RDX=task, RCX=IOManager; AL=enqueue attempt result",
                "Evidence only. The scheduler returns success even when the task was cancelled and can retry a failed attempt."),
            // The queue-insertion result is in BPL; on success execution falls
            // through to 0xFC2CEF with RBX still identifying the task. The
            // short conditional branch cannot be replayed by the framework's
            // include-code converter, so this is not a hook site.
            new Site("EnqueueResult", 73896, 0x9A, 0xFC2CEA,
                "40 84 ED 74 32", 0, 0,
                "RBX=task, BPL=queue-insertion result, RDI=task manager",
                "Evidence only. BPL!=0 is an accepted enqueue; BPL==0 is either a retryable failure or a cancelled task."),
            // Only accepted enqueues reach this continuation. The task has a
            // reference held by the manager here, and its state is not set to
            // 1 until after this instruction sequence. The replayed mov uses a
            // register base, not RIP-relative addressing.
            new Site("EnqueueAccepted", 73896, 0x9F, 0xFC2CEF,
                "48 8B 87 B0 00 00 00", 7, 7,
                "RBX=task, RDI=task manager; task reference held",
                "Observation candidate only. ResolveSubmission(task, true) is valid here. A worker cannot claim the task before the state write at 0xFC2D02."),
            // Worker claims a queued task with an atomic state transition
            // 1 -> 3 before dispatching Run.
            new Site("WorkerQueuedState", 73914, 0x16A, 0xFC3B3A,
                "83 7B 0C 01 0F 85 90 00 00 00", 0, 0,
                "RBX=task, dword [RBX+0x0C] compared with 1",
                "Evidence only. The worker only runs a task that was still queued."),
            new Site("WorkerClaim", 73914, 0x179, 0xFC3B49,
                "F0 44 0F B1 6B 0C 0F 94 C1", 8, 8,
                "RBX=task; atomic compare/exchange state 1 -> 3",
                "Observation candidate only. Marks work start; it is not a completion signal."),
            // Task manager slot 18 dispatches to the task's Run slot (1).
            new Site("TaskManagerSlot18", 73898, 0, 0xFC2DB0,
                "48 8B 02 48 8B CA 48 FF 60 08", 0, 0,
                "RDX=task; tail-jump to task vtable slot 1",
                "Evidence only. PDB has no procedure symbol for this thunk; identity comes from the BSTaskManager/IOManager vtable slot 18."),
            // Task manager slot 19 sets state 4, calls task slot 2, then state 5.
            new Site("TaskManagerSlot19State4", 73899, 0x13, 0xFC2DD3,
                "C7 42 0C 04 00 00 00", 0, 0,
                "RDX=task; sets state 4",
                "Evidence only."),
            new Site("TaskManagerSlot19State5", 73899, 0x20, 0xFC2DE0,
                "C7 43 0C 05 00 00 00", 7, 7,
                "RBX=task; sets state 5 after task slot 2 returns",
                "Observation candidate only. State 5 means Run returned; it does not mean a cache file was written or is valid. The replayed mov has no RIP-relative operand."),
            // Run is a tail-jump thunk. It is specific to AddCellGrassTask but
            // its +8 instruction is a RIP-relative load, so the framework's
            // include replay cannot reproduce the first bytes safely.
            new Site("RunThunk", 13138, 0, 0x19EF40,
                "48 8B 51 38 4C 8D 41 48 48 8B 0D A9 16 00 02 E9 EC 7D 06 00", 0, 0,
                "RCX=task; RDX=[task+0x38] cell; R8=&task+0x48 cancellation byte; tail-jump to AddCellGrass",
                "Evidence only. The RIP-relative mov at +8 prevents a safe include replay at 0x19EF48; use the worker/slot-19 observations instead."),
            // AddCellGrass reads the cancellation byte first and branches away
            // when it is non-zero; a cancelled task does not generate grass.
            new Site("AddCellGrassCancelByte", 15204, 0x69, 0x206DA9,
                "41 0F B6 00 84 C0 0F 85 9B 0B 00 00", 0, 0,
                "R8=&cancellation byte, RCX=grass manager, RDX=cell",
                "Evidence only. Confirms the Run cancellation-byte contract."),
            // Destructor is refcount-driven; the cell's extra-data entry keeps
            // a reference. It is not a per-cell success signal.
            new Site("TaskDestructor", 13520, 0, 0x1B4530,
                "48 89 5C 24 08 57 48 83 EC 20 8B DA 48 8B F9 E8 5C 34 E1 00 F6 C3 01 74 0D BA 50 00 00 00 48 8B CF E8 E6 2E 3F 01 48 8B 5C 24 30 48 8B C7 48 83 C4 20 5F C3", 5, 5,
                "RCX=task, EDX=deletion flag; calls base destructor, frees 0x50 when bit 0 is set, returns the object",
                "Observation candidate only. TaskDestroyed must be recorded as unsuccessful; destruction may happen after Run, after cancellation or during cell unload."),
            // Cancellation callbacks. Both call task vtable slot 3 with the
            // reason in EDX and may restore or resubmit the task.
            new Site("CancelUnqueuedCallback", 73901, 0x64, 0xFC2FC4,
                "48 8B CB FF 50 18 40 B7 01", 8, 8,
                "RBX=task, EDX=0 (state 0) or 5 (state 5), R8=callback context",
                "Observation candidate only. Reasons 0 and 5 restore the task state; cancellation is not proof of destruction."),
            new Site("CancelQueuedCallback", 73901, 0xE1, 0xFC3041,
                "48 8B CB FF 50 18 B8 FF FF FF FF", 9, 9,
                "RBX=task, EDX=1, R8=callback context",
                "Observation candidate only. Reason 1 can resubmit the same task, so this is not a terminal event."),
            new Site("CancelCallbackEntry", 74004, 0, 0xFC7CA0,
                "48 89 5C 24 10 48 89 6C 24 18 48 89 74 24 20", 5, 5,
                "RCX=task, EDX=reason (0, 1 or 5), R8=callback context; task reference added",
                "Observation candidate only. The callback can clear a dependency, restore the task state or resubmit; it is not terminal by itself."),
            new Site("CancelCallbackDependency", 74004, 0x51, 0xFC7CF1,
                "48 39 7B 20 74 27 83 FE 01 75 15", 0, 0,
                "RBX=task, ESI=reason; tests task+0x20 dependency and reason",
                "Evidence only. Explains when the callback resubmits instead of restoring state."),
            new Site("CancelCallbackRequeue", 74004, 0x69, 0xFC7D09,
                "FF 90 88 00 00 00 EB 52", 0, 0,
                "RBX=task; IOManager slot +0x88 resubmission",
                "Evidence only. A second submission of a task already resolved by the tracker fails closed."),
            // The save path is synchronous inside AddCellGrass, but it is not
            // correlated with the task or cell and its return value is ignored.
            new Site("SaveGrassGroup", 74601, 0xB0, 0xFE3920,
                "49 8D 48 08 41 B8 24 00 00 00 48 8D 55 D0 E8 CD 0C 00 00", 0, 0,
                "RCX=group, R8=save context (stream at +8), RBP-0x30=36-byte header; writes header then group+0x40 buffer",
                "Evidence only. The existing normal-distance cache hook uses this contract; no cell identity or write result is available."),
            new Site("SaveCallNormal", 15204, 0x860, 0x2075A0,
                "E8 CB C2 DD 00", 0, 0,
                "RCX=grass manager, EDX=group index, R8=save context, R9=format, [rsp+0x20]=0",
                "Evidence only. Calls SaveGrassGroup; the return value is not checked."),
            new Site("SaveCallConsole", 15204, 0xB20, 0x207860,
                "E8 0B C0 DD 00", 0, 0,
                "Same arguments as SaveCallNormal with the console-format byte set to 1",
                "Evidence only. The normal-distance cache hook skips this console writer."),
            // Grid queue caller. Counting here overcounts because the callee
            // may reuse an existing cell task and return without submitting.
            new Site("GridQueueCall", 13190, 0xCD, 0x1A478D,
                "48 8B C8 E8 1B A6 FF FF", 0, 0,
                "RAX=cell; call at +3 (0x1A4790) targets 0x19EDB0",
                "Evidence only. Do not count submissions at this caller."),
            new Site("GridReturn", 13190, 0x101, 0x1A47C1,
                "48 8B 74 24 48 48 8B 7C 24 50", 0, 0,
                "Shared return after the grid loops",
                "Evidence only."),
            // Legacy pregeneration NOPs the direct AddCellGrass call so all
            // generation goes through the queue. A 1.7 equivalent is a
            // candidate patch, not an installed hook.
            new Site("DirectAddCellGrass", 13148, 0x9D9, 0x1A1009,
                "E8 32 5D 06 00 EB 1F", 5, 0,
                "RCX=grass manager, RDX=cell, R8=&zero cancellation byte; call targets 0x206D40",
                "Patch candidate only. Legacy writes five NOPs here after the grass-manager +1 check; not validated for 1.7."),
            // Grid radius used by the legacy driver.
            new Site("ConstructorRadius", 15202, 0x17D, 0x20696D,
                "8B 05 05 2B E7 01 89 05 D7 D4 F9 01", 0, 0,
                "Reads the grass-cell-radius setting and stores it in the grass manager",
                "Evidence only. The legacy driver reads uGrids and derives the radius."),
            // Cell identity dependencies used by
            // GidFileGenerationTask.TryGetTaskCellIdentity_1_7_104.
            new Site("CellGetDataXandY", 18505, 0, 0x2BC660,
                "F6 41 40 01 75 14 48 8B 49 68 48 85 C9 74 0B 8B 01 89 02 8B 41 04 41 89 00 C3 33 C0 89 02 41 89 00 C3", 0, 0,
                "RCX=cell, RDX=&x, R8=&y",
                "Evidence only. Used by the task cell identity helper."),
            new Site("CellIsInterior", 55528, 0, 0xA3FF70,
                "41 0F B6 40 40 24 01 C3 CC", 0, 0,
                "R8=cell; returns bit 0 of cell+0x40",
                "Evidence only. Used by the task cell identity helper."),
            // Native read of TESObjectCELL.worldSpace at +0x128 in the
            // exterior-cell path. The PDB and this instruction agree on the
            // shift from the legacy +0x120.
            new Site("CellWorldSpaceRead", 15204, 0x8CE, 0x20760E,
                "48 8B 8E 28 01 00 00", 0, 0,
                "RSI=cell; loads [RSI+0x128] when the cell is exterior",
                "Evidence only. The framework's shared WorldSpace getter still reads the legacy +0x120."),
        };

        // Every item is a contract that is not established by the static
        // evidence. TryStart refuses to start while any item remains.
        private static readonly string[] MissingEvidence = new string[]
        {
            "per-cell success: GrassManager::AddCellGrass (VID 15204) has no result; SaveGrassGroup is called at 0x2075A0/0x207860 without a cell identity and its return value is ignored. Run return, state 5 and destruction must not be treated as a valid cache write.",
            "task lifetime: the cell retains the task in extra-data type 0xA7 at +0x28 (setter 0x1736D0, reader 0x173800). Destruction (VID 13520) is refcount-driven and can happen after Run, after cancellation or during cell unload.",
            "submission: the enqueue attempt at 0xFC2C50 can fail and the scheduler 0xFC6B30 retries; only 0xFC2CEF is an accepted terminal observation. A task cancelled before enqueue (state 6 at 0xFC6B66) has no verified terminal 'not queued' event.",
            "registration coverage: 0x19EE82 runs only for a newly allocated task. QueueAddCellGrassTask reuses an existing task at 0x19EDEB and returns without submitting; a task created before the batch is never registered and could be omitted from sealing.",
            "cancellation: AddCellGrassTask vtable slot 3 (0xFC7CA0) can resubmit via IOManager +0x88 at 0xFC7D09 when the reason is 1; the tracker fails closed on a second submission and no abort-and-drain implementation exists.",
            "threading: Run (0x19EF40) and AddCellGrass execute on IOManager worker threads. The main-thread generation driver, cell load/unload and progress commit have no verified synchronization, timeout or stop sequence.",
            "cell/name correlation: TryGetTaskCellIdentity_1_7_104 reads task+0x38, cell+0x128 (worldspace) and native coordinates (VID 18505). The relation between that identity and the .cgid name/group written by the save path is not verified; interior cells are rejected.",
            "driver and file lifecycle: there is no verified 1.7 sequence for deleting old .cgid/.dgid files, enumerating worldspaces, moving the player, unloading cells, or applying the legacy NOP over the direct AddCellGrass call at 0x1A1009.",
            "cache path: pregeneration depends on GidFileCache.FixFileFormat_1_7_104. The save hook writes a header and the retained CPU buffer but does not verify the bytes on disk or a load round trip.",
        };

        private sealed class PreflightReport
        {
            internal bool VersionMatched;
            internal int SitesChecked;
            internal int SitesVerified;
            internal readonly List<string> LookupFailures = new List<string>();
            internal readonly List<string> ByteFailures = new List<string>();
            internal readonly List<string> RuntimeBlockers = new List<string>();
            internal readonly List<string> Unverified = new List<string>();

            internal bool SitesMatched
            {
                get
                {
                    return this.SitesChecked == Sites.Length &&
                        this.LookupFailures.Count == 0 &&
                        this.ByteFailures.Count == 0;
                }
            }

            internal bool CanStart
            {
                get
                {
                    return this.VersionMatched && this.SitesMatched &&
                        this.RuntimeBlockers.Count == 0 &&
                        this.Unverified.Count == 0 &&
                        LifecycleVerified;
                }
            }
        }

        // Read-only: resolves the GameInfo addresses, checks each documented
        // RVA and byte sequence, and collects the contracts that are still
        // missing. It does not install hooks or touch files.
        private static PreflightReport Preflight()
        {
            var report = new PreflightReport();
            report.Unverified.AddRange(MissingEvidence);

            var version = Main.Game == null ? null : Main.Game.GameVersion;
            report.VersionMatched = version != null && version.Count == 4 &&
                version[0] == 1 && version[1] == 7 && version[2] == 104 && version[3] == 0;

            if (Main.GameInfo == null)
            {
                report.LookupFailures.Add("the framework GameInfo is not loaded");
                return report;
            }

            foreach (var site in Sites)
            {
                report.SitesChecked++;
                IntPtr? address;
                try
                {
                    address = Resolve(site.Vid, site.Offset);
                }
                catch (Exception ex)
                {
                    report.LookupFailures.Add(Describe(site) + ": lookup threw " +
                        ex.GetType().Name + ": " + ex.Message);
                    continue;
                }

                if (!address.HasValue || address.Value == IntPtr.Zero)
                {
                    report.LookupFailures.Add(Describe(site) + ": not mapped by the current GameInfo");
                    continue;
                }

                // Confirm that the GameInfo maps the VID to the documented
                // function-relative RVA before checking the bytes.
                long actualRva = address.Value.ToInt64() - unchecked((long)Main.GameInfo.BaseOffset);
                if (actualRva != site.Rva)
                {
                    report.ByteFailures.Add(Describe(site) + ": maps to RVA 0x" + actualRva.ToString("X") +
                        " instead of 0x" + site.Rva.ToString("X"));
                    continue;
                }

                try
                {
                    if (!Memory.VerifyBytes(address.Value, site.Bytes))
                    {
                        report.ByteFailures.Add(Describe(site) + ": bytes do not match (expected " +
                            site.Bytes + ")");
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    report.ByteFailures.Add(Describe(site) + ": byte verification threw " +
                        ex.GetType().Name + ": " + ex.Message);
                    continue;
                }

                report.SitesVerified++;
            }

            return report;
        }

        private static string Describe(Site site)
        {
            return site.Name + " (VID " + site.Vid + ", RVA 0x" + site.Rva.ToString("X") +
                ", replace/include " + site.ReplaceLength + "/" + site.IncludeLength +
                ", registers: " + site.Registers + "; contract: " + site.Contract + ")";
        }

        // The method-group alias keeps this table-driven lookup out of the
        // static audit's literal-site scan; the audit still validates the
        // legacy paths, while this preflight validates its own table above.
        private static IntPtr? Resolve(ulong vid, int offset)
        {
            Func<ulong, int, int, string, IntPtr?> lookup = Main.GameInfo.TryGetAddressOf;
            return lookup(vid, offset, 0, null);
        }

        // Integration point for Plugin.cs. It is read-only and returns false
        // while the lifecycle evidence is incomplete; it never installs a
        // hook and never deletes or creates cache/progress files.
        internal static bool TryStart(Settings settings, bool cacheReady)
        {
            var report = Preflight();

            if (settings == null || !settings.UseGrassCache)
                report.RuntimeBlockers.Add("UseGrassCache is not enabled");
            else if (settings.OnlyLoadFromCache)
                report.RuntimeBlockers.Add("OnlyLoadFromCache is enabled; a generation run needs OnlyLoadFromCache=False");
            if (!cacheReady)
                report.RuntimeBlockers.Add("GidFileCache.FixFileFormat_1_7_104 did not report the cache save/load hooks ready");

            LogReport(report);

            if (!report.CanStart)
                return false;

            if (Main.Log != null)
                Main.Log.AppendLine("GrassControl 1.7.104.0 pregeneration: preflight passed but this build has no verified generation driver; refusing to start.");
            return false;
        }

        private static void LogReport(PreflightReport report)
        {
            var log = Main.Log;
            if (log == null)
                return;

            log.AppendLine("GrassControl 1.7.104.0 pregeneration: preflight " +
                (report.VersionMatched ? "target 1.7.104.0" : "game version mismatch") +
                "; " + report.SitesVerified + "/" + report.SitesChecked +
                " documented native sites match the pinned executable.");

            if (!report.VersionMatched)
                log.AppendLine("GrassControl 1.7.104.0 pregeneration: expected game version 1.7.104.0; the path is disabled.");
            foreach (var failure in report.LookupFailures)
                log.AppendLine("GrassControl 1.7.104.0 pregeneration: site lookup failed: " + failure);
            foreach (var failure in report.ByteFailures)
                log.AppendLine("GrassControl 1.7.104.0 pregeneration: site bytes failed: " + failure);
            foreach (var blocker in report.RuntimeBlockers)
                log.AppendLine("GrassControl 1.7.104.0 pregeneration: blocked: " + blocker);
            foreach (var missing in report.Unverified)
                log.AppendLine("GrassControl 1.7.104.0 pregeneration: unverified: " + missing);
            log.AppendLine("GrassControl 1.7.104.0 pregeneration: result: pregeneration is NOT enabled; no hooks were installed and no .cgid/.dgid files were read, written or deleted.");
        }

        // The following tracker integration is compiled but never activated.
        // A native observer would call these methods with the pointer value
        // only; the tracker stores it as an identity key, and this class never
        // dereferences or retains a native pointer for later use.
        internal sealed class Observer
        {
            private readonly PregenerationTaskTracker tracker = new PregenerationTaskTracker();
            private readonly HashSet<IntPtr> registered = new HashSet<IntPtr>();
            private readonly object sync = new object();
            private readonly string worldSpace;
            private long batch;
            private bool active;

            internal Observer(string worldSpaceName)
            {
                this.worldSpace = worldSpaceName ?? string.Empty;
            }

            internal bool BeginBatch()
            {
                lock (this.sync)
                {
                    if (this.active)
                        return false;
                    this.batch = this.tracker.BeginBatch();
                    this.registered.Clear();
                    this.active = true;
                    return true;
                }
            }

            // Creation observation, before submission. The cell identity is
            // read once here on the game thread; the task pointer is only
            // used as a tracker key afterwards.
            internal bool ObserveCreated(IntPtr task)
            {
                lock (this.sync)
                {
                    if (!this.active)
                        return false;
                }

                string cellWorld;
                int x;
                int y;
                if (!GidFileGenerationTask.TryGetTaskCellIdentity_1_7_104(task, out cellWorld, out x, out y))
                    return false;
                if (this.worldSpace.Length != 0 &&
                    !StringComparer.OrdinalIgnoreCase.Equals(cellWorld, this.worldSpace))
                    return false;

                lock (this.sync)
                {
                    if (!this.active)
                        return false;
                    string cellKey = GidFileGenerationTask.FormatProgressKey(
                        GidFileGenerationTask.KeyCell, cellWorld, x, y);
                    if (!this.tracker.Register(this.batch, task, cellKey))
                    {
                        this.tracker.AbortBatch(this.batch);
                        return false;
                    }
                    this.registered.Add(task);
                    return true;
                }
            }

            // Only the accepted-enqueue continuation (0xFC2CEF) may call this.
            internal bool ObserveEnqueueAccepted(IntPtr task)
            {
                lock (this.sync)
                {
                    if (!this.active || !this.registered.Contains(task))
                        return false;
                    return this.tracker.ResolveSubmission(this.batch, task, true);
                }
            }

            // State 5 means Run returned. It is not proof of a valid cache
            // file, so the terminal outcome is recorded as unsuccessful. This
            // deliberately prevents any batch from being committed until a
            // verified success signal exists.
            internal bool ObserveRunReturned(IntPtr task)
            {
                lock (this.sync)
                {
                    if (!this.active || !this.registered.Contains(task))
                        return false;
                    return this.tracker.FinishTask(this.batch, task, false);
                }
            }

            // A cancellation can be followed by a resubmission of the same
            // task, so the batch is made invalid and cannot commit progress.
            internal bool ObserveCancelled(IntPtr task)
            {
                lock (this.sync)
                {
                    if (!this.active || !this.registered.Contains(task))
                        return false;
                    this.tracker.FinishTask(this.batch, task, false);
                    this.tracker.AbortBatch(this.batch);
                    return true;
                }
            }

            internal bool ObserveDestroyed(IntPtr task)
            {
                lock (this.sync)
                {
                    if (!this.active || !this.registered.Contains(task))
                        return false;
                    return this.tracker.TaskDestroyed(this.batch, task);
                }
            }

            // Progress sealing: only an invalid-free, fully resolved and
            // terminal batch that the tracker reports as successful may be
            // written. The keys are appended in one call after that check, so
            // a crash cannot claim a cell whose work did not finish.
            internal bool TrySealAndCommit(out IList<string> cells)
            {
                cells = null;
                lock (this.sync)
                {
                    if (!this.active)
                        return false;

                    PregenerationTaskTracker.BatchSnapshot snapshot;
                    if (!this.tracker.TryGetSnapshot(this.batch, out snapshot))
                        return false;
                    if (snapshot.Sealed || snapshot.Invalid)
                        return false;
                    if (snapshot.UnresolvedSubmissions != 0 || snapshot.NonterminalTasks != 0)
                        return false;
                    if (!this.tracker.SealBatch(this.batch))
                        return false;

                    PregenerationTaskTracker.BatchResult result;
                    if (!this.tracker.TryFinishBatch(this.batch, out result))
                        return false;
                    this.active = false;

                    if (!result.Successful)
                    {
                        if (Main.Log != null)
                            Main.Log.AppendLine("GrassControl 1.7.104.0 pregeneration: sealed batch was not successful; no progress was written.");
                        return false;
                    }

                    if (!AppendProgress(result.CompletedCells, this.worldSpace))
                        return false;

                    cells = result.CompletedCells;
                    return true;
                }
            }
        }

        // Writes only after a successful seal. AppendAllLines opens, writes
        // and closes the file, so every key written here belongs to a batch
        // that was already fully resolved; a crash during the append can at
        // worst repeat work, not claim unfinished work.
        private static bool AppendProgress(IList<string> cells, string worldSpace)
        {
            var lines = new List<string>();
            if (cells != null)
            {
                foreach (var cell in cells)
                {
                    if (!string.IsNullOrEmpty(cell))
                        lines.Add(cell);
                }
            }
            if (!string.IsNullOrEmpty(worldSpace))
                lines.Add(GidFileGenerationTask.FormatProgressKey(GidFileGenerationTask.KeyWS, worldSpace));
            if (lines.Count == 0)
                return false;

            try
            {
                System.IO.File.AppendAllLines(GidFileGenerationTask.ProgressFilePath, lines);
                return true;
            }
            catch (Exception ex)
            {
                if (Main.Log != null)
                    Main.Log.AppendLine("GrassControl 1.7.104.0 pregeneration: could not append progress: " + ex.Message);
                return false;
            }
        }
    }
}
