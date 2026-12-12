namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Sparse list positions of the Durable engine (§3.4, M8-04). A push at the head takes the head position minus
    /// <see cref="Implementations.PostgresqlListMethods.PositionGap"/> (the tail plus it at the tail), the first
    /// element of an empty list goes at zero, and an insert between two neighbors takes their midpoint. When no
    /// integer remains between the neighbors, or an end would leave the 64-bit range, the list is renumbered with
    /// <see cref="Implementations.PostgresqlListMethods.RenumberAsync"/> inside the command's transaction (order
    /// preserved, gap restored, centred on zero) and the allocation is retried.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Private-Methods-ListPositions

        /// <summary>
        /// Place a run of elements at one end of a list, keeping the run's order: <paramref name="run"/>[0] ends
        /// nearest the head. Records the change.
        /// </summary>
        /// <param name="s">Session.</param>
        /// <param name="container">Container.</param>
        /// <param name="extent">List row.</param>
        /// <param name="run">Elements in final list order.</param>
        /// <param name="atHead">Place at the head (else the tail).</param>
        /// <param name="command">Event name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        private async Task ListPlaceRunAsync(PostgresqlEngineSession s, DataTypeContainer container, Extent extent, IReadOnlyList<byte[]> run, bool atHead, string command, CancellationToken token)
        {
            int n = run.Count;
            if (n == 0) return;
            await s.PrepareChangeAsync(container, extent, token).ConfigureAwait(false);
            long gap = Pg.Lists.PositionGap;
            long span = gap * n;

            ListPositionBounds bounds = await Pg.Lists.GetBoundsAsync(s.Connection, s.Transaction, extent.Id, token).ConfigureAwait(false);
            if (bounds.Head.HasValue && bounds.Tail.HasValue && !ListEndHasRoom(bounds, atHead, span))
            {
                bounds = await Pg.Lists.RenumberAsync(s.Connection, s.Transaction, extent.Id, token).ConfigureAwait(false);
                if (!ListEndHasRoom(bounds, atHead, span)) throw new CommandException("ERR list position space exhausted");
            }

            long[] positions = new long[n];
            byte[][] values = new byte[n][];
            long bytes = 0;
            for (int i = 0; i < n; i++)
            {
                long position;
                if (!bounds.Head.HasValue || !bounds.Tail.HasValue)
                {
                    position = atHead ? -gap * (n - 1 - i) : gap * i;
                }
                else if (atHead)
                {
                    position = bounds.Head.Value - gap * (n - i);
                }
                else
                {
                    position = bounds.Tail.Value + gap * (i + 1);
                }
                positions[i] = position;
                values[i] = run[i];
                bytes += PostgresqlMemberBytes.ListElement(run[i]);
            }

            await Pg.Lists.InsertRunAsync(s.Connection, s.Transaction, extent.Id, positions, values, token).ConfigureAwait(false);
            s.Changed(container, extent, n, bytes, command);
        }

        /// <summary>
        /// A free position immediately before or after the first element equal to the pivot, renumbering once when
        /// the gap is exhausted. Null when the pivot is absent.
        /// </summary>
        /// <param name="s">Session.</param>
        /// <param name="extent">List row.</param>
        /// <param name="pivot">Pivot value.</param>
        /// <param name="before">Before the pivot (else after).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Position, or null.</returns>
        private async Task<long?> ListAllocateBesideAsync(PostgresqlEngineSession s, Extent extent, byte[] pivot, bool before, CancellationToken token)
        {
            long gap = Pg.Lists.PositionGap;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                long? pivotPosition = await Pg.Lists.FirstPositionOfAsync(s.Connection, s.Transaction, extent.Id, pivot, token).ConfigureAwait(false);
                if (!pivotPosition.HasValue) return null;
                long p = pivotPosition.Value;

                ListItem? neighbor = await Pg.Lists.GetNeighborAsync(s.Connection, s.Transaction, extent.Id, p, !before, token).ConfigureAwait(false);
                if (neighbor == null)
                {
                    if (before && p >= Int64.MinValue + gap) return p - gap;
                    if (!before && p <= Int64.MaxValue - gap) return p + gap;
                }
                else
                {
                    long low = Math.Min(p, neighbor.Position);
                    long high = Math.Max(p, neighbor.Position);
                    ulong distance = unchecked((ulong)(high - low));
                    if (distance >= 2) return unchecked(low + (long)(distance / 2));
                }

                await Pg.Lists.RenumberAsync(s.Connection, s.Transaction, extent.Id, token).ConfigureAwait(false);
            }
            throw new CommandException("ERR list position space exhausted");
        }

        private static bool ListEndHasRoom(ListPositionBounds bounds, bool atHead, long span)
        {
            if (!bounds.Head.HasValue || !bounds.Tail.HasValue) return true;
            if (atHead) return bounds.Head.Value >= Int64.MinValue + span;
            return bounds.Tail.Value <= Int64.MaxValue - span;
        }

        #endregion
    }
}
