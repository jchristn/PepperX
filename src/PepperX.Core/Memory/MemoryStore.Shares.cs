namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Payloads several holders share (archive/FILE_PROTOCOLS_PLAN.md FP19.2): each is charged once, in full, because any holder of one
    /// byte of it keeps all of it in memory. While a payload is charged as an entry's own value or as a stored payload record (a
    /// "native" charge), those who share it pay nothing. Otherwise one sharer is charged; when it goes, the next one is.
    /// Lock order: the payload, then the holder.
    /// </summary>
    public sealed partial class MemoryStore
    {
        #region Internal-Methods

        /// <summary>
        /// The distinct payloads a piece list holds, or null for none.
        /// </summary>
        /// <param name="pieces">Pieces, or null.</param>
        /// <returns>Payloads.</returns>
        internal static List<MemoryPayload>? PayloadsOf(IReadOnlyList<ContentPiece>? pieces)
        {
            if (pieces == null || pieces.Count == 0) return null;
            List<MemoryPayload> payloads = new List<MemoryPayload>();
            HashSet<MemoryPayload> seen = new HashSet<MemoryPayload>(ReferenceEqualityComparer.Instance);
            MemoryPayload? last = null;
            foreach (ContentPiece piece in pieces)
            {
                MemoryPayload? payload = piece.MemorySource;
                if (payload == null || ReferenceEquals(payload, last)) continue;
                last = payload;
                if (seen.Add(payload)) payloads.Add(payload);
            }
            return payloads.Count > 0 ? payloads : null;
        }

        /// <summary>
        /// Bytes that sharing payloads would add to the used bytes: those nobody is charged for yet.
        /// </summary>
        /// <param name="payloads">Payloads, or null.</param>
        /// <returns>Bytes.</returns>
        internal static long UnchargedBytes(IReadOnlyList<MemoryPayload>? payloads)
        {
            if (payloads == null) return 0;
            long bytes = 0;
            foreach (MemoryPayload payload in payloads)
            {
                lock (payload)
                {
                    if (payload.Natives == 0 && payload.ChargedTo == null) bytes += payload.AccountedBytes;
                }
            }
            return bytes;
        }

        /// <summary>
        /// Share payloads. The holder is charged for those nobody is charged for, without admission.
        /// </summary>
        /// <param name="holder">Holder.</param>
        /// <param name="payloads">Payloads, each once, or null.</param>
        internal void Share(MemoryHolder holder, IReadOnlyList<MemoryPayload>? payloads)
        {
            if (payloads == null) return;
            foreach (MemoryPayload payload in payloads)
            {
                if (payload.Length == 0) continue;
                lock (payload)
                {
                    payload.Sharers ??= new HashSet<MemoryHolder>(ReferenceEqualityComparer.Instance);
                    payload.Sharers.Add(holder);
                    if (payload.Natives == 0 && payload.ChargedTo == null) ChargeLocked(payload, holder);
                }
            }
        }

        /// <summary>
        /// Stop sharing payloads. What the holder was charged goes to another sharer, or is released with the payload.
        /// </summary>
        /// <param name="holder">Holder.</param>
        /// <param name="payloads">The payloads it shared, or null.</param>
        internal void Unshare(MemoryHolder holder, IReadOnlyList<MemoryPayload>? payloads)
        {
            if (payloads == null) return;
            foreach (MemoryPayload payload in payloads)
            {
                if (payload.Length == 0) continue;
                lock (payload)
                {
                    if (payload.Sharers == null || !payload.Sharers.Remove(holder)) continue;
                    if (payload.Sharers.Count == 0) payload.Sharers = null;
                    if (!ReferenceEquals(payload.ChargedTo, holder)) continue;
                    DischargeLocked(payload);
                    ChargeNextLocked(payload);
                }
            }
        }

        /// <summary>
        /// A payload is now charged as a value of its own or as a stored record, so no sharer pays for it.
        /// </summary>
        /// <param name="payload">Payload, or null.</param>
        internal void AddNative(MemoryPayload? payload)
        {
            if (payload == null || payload.Length == 0) return;
            lock (payload)
            {
                payload.Natives++;
                if (payload.ChargedTo != null) DischargeLocked(payload);
            }
        }

        /// <summary>
        /// A native charge ends (the caller releases its bytes): with the last one, a sharer pays.
        /// </summary>
        /// <param name="payload">Payload, or null.</param>
        internal void RemoveNative(MemoryPayload? payload)
        {
            if (payload == null || payload.Length == 0) return;
            lock (payload)
            {
                payload.Natives--;
                ChargeNextLocked(payload);
            }
        }

        /// <summary>
        /// Attribute a holder's bytes: to the entries, to the staged bytes, or to neither. The used bytes do not change.
        /// </summary>
        /// <param name="holder">Holder.</param>
        /// <param name="container">The container it counts in, or null.</param>
        /// <param name="state">New state.</param>
        /// <returns>The holder's accounted bytes.</returns>
        internal long Attribute(MemoryHolder holder, MemoryContainer? container, MemoryHolderStateEnum state)
        {
            lock (holder)
            {
                long bytes = holder.AccountedBytes;
                if (holder.HolderState == state) return bytes;
                AddToState(holder, container, -bytes);
                holder.HolderState = state;
                AddToState(holder, container, bytes);
                return bytes;
            }
        }

        #endregion

        #region Private-Methods

        private void AddToState(MemoryHolder holder, MemoryContainer? container, long delta)
        {
            if (holder.HolderState == MemoryHolderStateEnum.Entry)
            {
                _Accountant.AddEntryBytes(holder.HolderType, delta);
                container?.AddAccountedBytes(delta);
            }
            else if (holder.HolderState == MemoryHolderStateEnum.Pinned)
            {
                _Accountant.AddStagedBytes(delta);
            }
        }

        private void ChargeNextLocked(MemoryPayload payload)
        {
            if (payload.Natives > 0 || payload.ChargedTo != null || payload.Sharers == null) return;
            foreach (MemoryHolder next in payload.Sharers)
            {
                ChargeLocked(payload, next);
                return;
            }
        }

        private void ChargeLocked(MemoryPayload payload, MemoryHolder holder)
        {
            long bytes = payload.AccountedBytes;
            payload.ChargedTo = holder;
            _Accountant.Charge(bytes);
            lock (holder)
            {
                holder.AddSharedBytes(bytes);
                AddToState(holder, GetContainer(holder.HolderContainerId), bytes);
            }
        }

        private void DischargeLocked(MemoryPayload payload)
        {
            long bytes = payload.AccountedBytes;
            MemoryHolder holder = payload.ChargedTo!;
            payload.ChargedTo = null;
            lock (holder)
            {
                holder.AddSharedBytes(-bytes);
                AddToState(holder, GetContainer(holder.HolderContainerId), -bytes);
            }
            _Accountant.Release(bytes);
        }

        #endregion
    }
}
