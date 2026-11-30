using System;
using System.Collections.Generic;

namespace GrassControl
{
    // Native hooks must register before submission, resolve only an observed
    // queue outcome, and report completion or destruction. The tracker never
    // retains or dereferences the task pointer. No 1.7 hooks use this yet.
    internal sealed class PregenerationTaskTracker
    {
        private sealed class TaskState
        {
            internal string CellKey;
            internal bool SubmissionResolved;
            internal bool Queued;
            internal bool Terminal;
            internal bool Completed;
        }

        internal sealed class BatchResult
        {
            internal BatchResult(bool successful, IList<string> cells)
            {
                Successful = successful;
                CompletedCells = new List<string>(cells).AsReadOnly();
            }

            internal readonly bool Successful;
            internal readonly IList<string> CompletedCells;
        }

        // Counters are snapshots only; they do not make a native pointer safe
        // to dereference or establish that a submitted task is still alive.
        internal sealed class BatchSnapshot
        {
            internal long Batch;
            internal bool Sealed;
            internal bool Invalid;
            internal int Registered;
            internal int VerifiedEmptyCells;
            internal int UnresolvedSubmissions;
            internal int NonterminalTasks;
            internal int FailedTasks;
        }

        private readonly object sync = new object();
        private readonly Dictionary<IntPtr, TaskState> tasks = new Dictionary<IntPtr, TaskState>();
        private readonly HashSet<string> verifiedEmptyCells = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private long nextBatch;
        private long activeBatch;
        private bool sealedBatch;
        private bool invalidBatch;

        internal long BeginBatch()
        {
            lock (sync)
            {
                if (activeBatch != 0)
                    throw new InvalidOperationException("A pregeneration batch is already active.");
                if (nextBatch == long.MaxValue)
                    throw new InvalidOperationException("Pregeneration batch identifiers exhausted.");
                activeBatch = ++nextBatch;
                sealedBatch = false;
                invalidBatch = false;
                tasks.Clear();
                verifiedEmptyCells.Clear();
                return activeBatch;
            }
        }

        // Register before the task can be submitted or run. A duplicate pointer
        // makes the batch fail closed, including pointer reuse after destruction.
        internal bool Register(long batch, IntPtr task, string cellKey)
        {
            lock (sync)
            {
                if (batch != activeBatch || batch == 0)
                    return false;
                if (sealedBatch || task == IntPtr.Zero || string.IsNullOrEmpty(cellKey) ||
                    tasks.ContainsKey(task) || verifiedEmptyCells.Contains(cellKey))
                {
                    invalidBatch = true;
                    return false;
                }
                tasks.Add(task, new TaskState { CellKey = cellKey });
                return true;
            }
        }

        // The caller must establish absence independently. A missing or failed
        // task notification is not evidence that a cell is empty.
        internal bool RecordVerifiedEmptyCell(long batch, string cellKey)
        {
            lock (sync)
            {
                if (batch == 0 || batch != activeBatch)
                    return false;
                if (sealedBatch || string.IsNullOrEmpty(cellKey))
                {
                    invalidBatch = true;
                    return false;
                }
                foreach (var state in tasks.Values)
                {
                    if (StringComparer.OrdinalIgnoreCase.Equals(state.CellKey, cellKey))
                    {
                        invalidBatch = true;
                        return false;
                    }
                }
                verifiedEmptyCells.Add(cellKey);
                return true;
            }
        }

        // queued must reflect an observed enqueue, not IOManager's success
        // return, which can also mean that an already-cancelled task was skipped.
        internal bool ResolveSubmission(long batch, IntPtr task, bool queued)
        {
            lock (sync)
            {
                TaskState state;
                if (batch == 0 || batch != activeBatch || !tasks.TryGetValue(task, out state))
                    return false;
                if (state.SubmissionResolved)
                {
                    invalidBatch = true;
                    return false;
                }
                state.SubmissionResolved = true;
                state.Queued = queued;
                if (!queued)
                {
                    if (state.Completed)
                        invalidBatch = true;
                    state.Terminal = true;
                    state.Completed = false;
                }
                return true;
            }
        }

        // succeeded is provided only after the caller has checked the result of
        // the grass work; entering or returning from a native hook alone is not
        // proof of a valid cache file.
        internal bool FinishTask(long batch, IntPtr task, bool succeeded)
        {
            lock (sync)
            {
                TaskState state;
                if (batch == 0 || batch != activeBatch || !tasks.TryGetValue(task, out state))
                    return false;
                if (state.Terminal)
                    return false;
                state.Terminal = true;
                state.Completed = succeeded;
                return true;
            }
        }

        // Destruction without a prior successful completion cancels the task.
        // Destruction after completion is a harmless duplicate notification.
        internal bool TaskDestroyed(long batch, IntPtr task)
        {
            return FinishTask(batch, task, false);
        }

        internal bool SealBatch(long batch)
        {
            lock (sync)
            {
                if (batch == 0 || batch != activeBatch || sealedBatch)
                    return false;
                sealedBatch = true;
                return true;
            }
        }

        // Stop accepting new tasks and prevent any progress from being
        // committed. Existing tasks still need terminal notifications; aborting
        // is not proof that native work has stopped or that pointers are free.
        internal bool AbortBatch(long batch)
        {
            lock (sync)
            {
                if (batch == 0 || batch != activeBatch)
                    return false;
                invalidBatch = true;
                sealedBatch = true;
                return true;
            }
        }

        internal bool TryGetSnapshot(long batch, out BatchSnapshot snapshot)
        {
            lock (sync)
            {
                snapshot = null;
                if (batch == 0 || batch != activeBatch)
                    return false;
                var current = new BatchSnapshot
                {
                    Batch = batch,
                    Sealed = sealedBatch,
                    Invalid = invalidBatch,
                    Registered = tasks.Count,
                    VerifiedEmptyCells = verifiedEmptyCells.Count
                };
                foreach (var state in tasks.Values)
                {
                    if (!state.SubmissionResolved)
                        current.UnresolvedSubmissions++;
                    if (!state.Terminal)
                        current.NonterminalTasks++;
                    if ((state.SubmissionResolved && !state.Queued) || (state.Terminal && !state.Completed))
                        current.FailedTasks++;
                }
                snapshot = current;
                return true;
            }
        }

        // Results are consumable only after all registered submissions are
        // resolved and all tasks are terminal. Failed or unverified empty
        // batches never authorize progress.
        internal bool TryFinishBatch(long batch, out BatchResult result)
        {
            lock (sync)
            {
                result = null;
                if (batch == 0 || batch != activeBatch || !sealedBatch)
                    return false;
                foreach (var state in tasks.Values)
                    if (!state.SubmissionResolved || !state.Terminal)
                        return false;

                bool successful = !invalidBatch && (tasks.Count != 0 || verifiedEmptyCells.Count != 0);
                var cells = new HashSet<string>(verifiedEmptyCells, StringComparer.OrdinalIgnoreCase);
                foreach (var state in tasks.Values)
                {
                    if (!state.Queued || !state.Completed)
                        successful = false;
                    if (state.Queued && state.Completed)
                        cells.Add(state.CellKey);
                }
                result = new BatchResult(successful, successful ? new List<string>(cells) : new List<string>());
                activeBatch = 0;
                tasks.Clear();
                verifiedEmptyCells.Clear();
                return true;
            }
        }
    }
}
