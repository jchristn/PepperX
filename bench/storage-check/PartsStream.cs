namespace PepperX.Bench.StorageCheck
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Storage;

    /// <summary>
    /// The parts of an upload, one after another.
    /// </summary>
    internal sealed class PartsStream : ForwardStream
    {
        private readonly IExtentStorageDriver _Driver;
        private readonly Queue<string> _Parts;
        private Stream? _Current = null;

        internal PartsStream(IExtentStorageDriver driver, IEnumerable<string> parts)
        {
            _Driver = driver;
            _Parts = new Queue<string>(parts);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (true)
            {
                if (_Current == null)
                {
                    if (_Parts.Count == 0) return 0;
                    _Current = await _Driver.OpenPartAsync(_Parts.Dequeue(), cancellationToken).ConfigureAwait(false);
                }
                int count = await _Current.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (count > 0) return count;
                await _Current.DisposeAsync().ConfigureAwait(false);
                _Current = null;
            }
        }
    }
}
