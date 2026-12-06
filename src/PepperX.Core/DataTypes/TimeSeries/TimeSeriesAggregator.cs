namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using System.IO;

    /// <summary>
    /// One aggregation context of RedisTimeSeries (<c>compaction.c</c>): the running state of one bucket for one
    /// aggregation type, used by aggregated ranges, compaction rules, and <c>REDUCE</c>. Each type keeps Redis's
    /// arithmetic, its validity rule (NaN is skipped except by <c>countNaN</c> and <c>countAll</c>), its empty-bucket
    /// value (<c>EMPTY</c>), and for <c>twa</c> the neighbor interpolation across bucket edges. Not thread safe.
    /// </summary>
    public sealed class TimeSeriesAggregator
    {
        #region Public-Members

        /// <summary>
        /// Aggregation type.
        /// </summary>
        public TimeSeriesAggregationEnum Type { get; }

        /// <summary>
        /// Whether the context aggregates a reversed range (only <c>twa</c> depends on direction).
        /// </summary>
        public bool Reverse { get; private set; }

        #endregion

        #region Private-Members

        private const long _Dc = 0;

        private double _Value = 0;
        private long _Ts = 0;
        private bool _Fresh = true;

        private double _AvgValue = 0;
        private ulong _AvgCount = 0;
        private bool _AvgOverflow = false;

        private double _Sum = 0;
        private double _Sum2 = 0;
        private ulong _Count = 0;

        private double _Min = Double.MaxValue;
        private double _Max = -Double.MaxValue;

        private double _TwaRes = 0;
        private long _TwaPrevTs = _Dc;
        private double _TwaPrevValue = _Dc;
        private long _TwaBucketStart = _Dc;
        private long _TwaBucketEnd = _Dc;
        private long _TwaFirstTs = _Dc;
        private long _TwaLastTs = _Dc;
        private bool _TwaFirstBucket = true;
        private long _TwaIteration = 0;

        private static readonly Dictionary<string, TimeSeriesAggregationEnum> _ByName = BuildNames();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty context.
        /// </summary>
        /// <param name="type">Aggregation type.</param>
        /// <param name="reverse">Whether the range is reversed.</param>
        public TimeSeriesAggregator(TimeSeriesAggregationEnum type, bool reverse = false)
        {
            Type = type;
            Reverse = reverse;
            if (type == TimeSeriesAggregationEnum.Last) _Value = Double.NaN;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse an aggregation name, ignoring case (<c>avg</c>, <c>std.p</c>, <c>countNaN</c>, ...).
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="type">Type.</param>
        /// <returns>True when known.</returns>
        public static bool TryParse(string name, out TimeSeriesAggregationEnum type)
        {
            type = TimeSeriesAggregationEnum.Avg;
            if (String.IsNullOrEmpty(name)) return false;
            return _ByName.TryGetValue(name.ToLowerInvariant(), out type);
        }

        /// <summary>
        /// Upper-case name as <c>TS.INFO</c> lists rules (<c>AVG</c>, <c>STD.P</c>, <c>COUNTNAN</c>).
        /// </summary>
        /// <param name="type">Type.</param>
        /// <returns>Name.</returns>
        public static string UpperName(TimeSeriesAggregationEnum type)
        {
            return LowerName(type).ToUpperInvariant();
        }

        /// <summary>
        /// Lower-case name as the RESP3 <c>aggregators</c> and <c>__reducer__</c> entries show it.
        /// </summary>
        /// <param name="type">Type.</param>
        /// <returns>Name.</returns>
        public static string LowerName(TimeSeriesAggregationEnum type)
        {
            switch (type)
            {
                case TimeSeriesAggregationEnum.Avg: return "avg";
                case TimeSeriesAggregationEnum.Sum: return "sum";
                case TimeSeriesAggregationEnum.Min: return "min";
                case TimeSeriesAggregationEnum.Max: return "max";
                case TimeSeriesAggregationEnum.Range: return "range";
                case TimeSeriesAggregationEnum.Count: return "count";
                case TimeSeriesAggregationEnum.First: return "first";
                case TimeSeriesAggregationEnum.Last: return "last";
                case TimeSeriesAggregationEnum.StdP: return "std.p";
                case TimeSeriesAggregationEnum.StdS: return "std.s";
                case TimeSeriesAggregationEnum.VarP: return "var.p";
                case TimeSeriesAggregationEnum.VarS: return "var.s";
                case TimeSeriesAggregationEnum.Twa: return "twa";
                case TimeSeriesAggregationEnum.CountNan: return "countnan";
                case TimeSeriesAggregationEnum.CountAll: return "countall";
                default: return "unknown";
            }
        }

        /// <summary>
        /// Whether a sample value counts for this type (Redis <c>isValueValid</c>).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>True when the value is aggregated.</returns>
        public bool IsValueValid(double value)
        {
            if (Type == TimeSeriesAggregationEnum.CountNan) return Double.IsNaN(value);
            if (Type == TimeSeriesAggregationEnum.CountAll) return true;
            return !Double.IsNaN(value);
        }

        /// <summary>
        /// Add a sample (Redis <c>appendValue</c>; callers check <see cref="IsValueValid"/> first where Redis does).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="timestamp">Timestamp.</param>
        public void Append(double value, long timestamp)
        {
            switch (Type)
            {
                case TimeSeriesAggregationEnum.Avg:
                    AvgAdd(value);
                    break;
                case TimeSeriesAggregationEnum.Sum:
                    _Value += value;
                    break;
                case TimeSeriesAggregationEnum.Count:
                case TimeSeriesAggregationEnum.CountNan:
                case TimeSeriesAggregationEnum.CountAll:
                    _Value++;
                    break;
                case TimeSeriesAggregationEnum.Min:
                    if (value < _Min) _Min = value;
                    break;
                case TimeSeriesAggregationEnum.Max:
                    if (value > _Max) _Max = value;
                    break;
                case TimeSeriesAggregationEnum.Range:
                    if (value > _Max) _Max = value;
                    if (value < _Min) _Min = value;
                    break;
                case TimeSeriesAggregationEnum.First:
                    if (_Fresh || timestamp < _Ts)
                    {
                        _Fresh = false;
                        _Value = value;
                        _Ts = timestamp;
                    }
                    break;
                case TimeSeriesAggregationEnum.Last:
                    if (_Fresh || timestamp >= _Ts)
                    {
                        _Value = value;
                        _Ts = timestamp;
                        _Fresh = false;
                    }
                    break;
                case TimeSeriesAggregationEnum.StdP:
                case TimeSeriesAggregationEnum.StdS:
                case TimeSeriesAggregationEnum.VarP:
                case TimeSeriesAggregationEnum.VarS:
                    _Count++;
                    _Sum += value;
                    _Sum2 += value * value;
                    break;
                case TimeSeriesAggregationEnum.Twa:
                    TwaAdd(value, timestamp);
                    break;
            }
        }

        /// <summary>
        /// The bucket's value (Redis <c>finalize</c>). For <c>avg</c> with no samples Redis fails and leaves the
        /// value unset; this returns NaN then.
        /// </summary>
        /// <returns>Value.</returns>
        public double Finalize()
        {
            switch (Type)
            {
                case TimeSeriesAggregationEnum.Avg:
                    if (_AvgCount == 0) return Double.NaN;
                    return _AvgOverflow ? _AvgValue : _AvgValue / _AvgCount;
                case TimeSeriesAggregationEnum.Min:
                    return _Min;
                case TimeSeriesAggregationEnum.Max:
                    return _Max;
                case TimeSeriesAggregationEnum.Range:
                    return _Max - _Min;
                case TimeSeriesAggregationEnum.VarP:
                    return _Count == 0 ? 0 : Variance(_Sum, _Sum2, _Count);
                case TimeSeriesAggregationEnum.VarS:
                    return SampleVariance();
                case TimeSeriesAggregationEnum.StdP:
                    return Math.Sqrt(_Count == 0 ? 0 : Variance(_Sum, _Sum2, _Count));
                case TimeSeriesAggregationEnum.StdS:
                    return Math.Sqrt(SampleVariance());
                case TimeSeriesAggregationEnum.Twa:
                    if (_TwaLastTs == _TwaFirstTs) return _TwaPrevValue;
                    return _TwaRes / Math.Abs(_TwaLastTs - _TwaFirstTs);
                default:
                    return _Value;
            }
        }

        /// <summary>
        /// The value of an empty bucket under <c>EMPTY</c> (Redis <c>finalizeEmpty</c>): 0 for the counts and
        /// <c>sum</c>, the carried value for <c>last</c>, NaN otherwise (<c>twa</c> is interpolated by the caller).
        /// </summary>
        /// <returns>Value.</returns>
        public double FinalizeEmpty()
        {
            switch (Type)
            {
                case TimeSeriesAggregationEnum.Sum:
                case TimeSeriesAggregationEnum.Count:
                case TimeSeriesAggregationEnum.CountNan:
                case TimeSeriesAggregationEnum.CountAll:
                    return 0;
                case TimeSeriesAggregationEnum.Last:
                    return _Value;
                default:
                    return Double.NaN;
            }
        }

        /// <summary>
        /// Start a new bucket (Redis <c>resetContext</c>; <c>last</c> keeps its value for empty-bucket carry-over).
        /// </summary>
        public void Reset()
        {
            switch (Type)
            {
                case TimeSeriesAggregationEnum.Last:
                    _Fresh = true;
                    break;
                case TimeSeriesAggregationEnum.Twa:
                    TwaInit();
                    break;
                default:
                    _Value = 0;
                    _Ts = 0;
                    _Fresh = true;
                    _AvgValue = 0;
                    _AvgCount = 0;
                    _AvgOverflow = false;
                    _Sum = 0;
                    _Sum2 = 0;
                    _Count = 0;
                    _Min = Double.MaxValue;
                    _Max = -Double.MaxValue;
                    break;
            }
        }

        /// <summary>
        /// A copy of the context (Redis <c>cloneContext</c>, used for <c>LATEST</c>).
        /// </summary>
        /// <returns>Copy.</returns>
        public TimeSeriesAggregator Clone()
        {
            return (TimeSeriesAggregator)MemberwiseClone();
        }

        /// <summary>
        /// <c>last</c> only: plant the older neighbor's value for an empty-bucket gap (Redis <c>LastValueSeedLocf</c>).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="timestamp">Timestamp.</param>
        public void SeedLastValue(double value, long timestamp)
        {
            _Value = value;
            _Ts = timestamp;
        }

        /// <summary>
        /// <c>last</c> only: whether no sample was ever appended (Redis <c>LastValueIsUnseeded</c>).
        /// </summary>
        /// <returns>True when unseeded.</returns>
        public bool IsLastUnseeded()
        {
            return Double.IsNaN(_Value);
        }

        /// <summary>
        /// <c>twa</c> only: the bucket edges (Redis <c>addBucketParams</c>).
        /// </summary>
        /// <param name="bucketStart">Bucket start.</param>
        /// <param name="bucketEnd">Bucket end.</param>
        public void AddBucketParams(long bucketStart, long bucketEnd)
        {
            if (Type != TimeSeriesAggregationEnum.Twa) return;
            if (Reverse)
            {
                long t = bucketStart;
                bucketStart = bucketEnd;
                bucketEnd = t;
            }
            _TwaBucketStart = bucketStart;
            _TwaBucketEnd = bucketEnd;
        }

        /// <summary>
        /// <c>twa</c> only: the last valid sample before the bucket (Redis <c>addPrevBucketLastSample</c>).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="timestamp">Timestamp.</param>
        public void AddPrevBucketLastSample(double value, long timestamp)
        {
            if (Type != TimeSeriesAggregationEnum.Twa) return;
            _TwaPrevValue = value;
            _TwaPrevTs = timestamp;
            _TwaFirstBucket = false;
        }

        /// <summary>
        /// <c>twa</c> only: the first valid sample after the bucket (Redis <c>addNextBucketFirstSample</c>).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="timestamp">Timestamp.</param>
        public void AddNextBucketFirstSample(double value, long timestamp)
        {
            if (Type != TimeSeriesAggregationEnum.Twa) return;
            long t1 = _TwaPrevTs;
            long t2 = timestamp;
            double v1 = _TwaPrevValue;
            double v2 = value;
            if (Reverse)
            {
                long tt = t1;
                t1 = t2;
                t2 = tt;
                double vv = v1;
                v1 = v2;
                v2 = vv;
            }
            double deltaTime = unchecked((double)(ulong)(t2 - t1));
            double deltaVal = v2 - v1;
            long tb = _TwaBucketEnd;
            double vab = v1 + (unchecked((double)(ulong)(tb - t1)) * deltaVal) / deltaTime;
            if (!Reverse) _TwaRes += ((vab + v1) * unchecked((double)(ulong)(tb - t1))) / 2.0;
            else _TwaRes += ((vab + v2) * unchecked((double)(ulong)(t2 - tb))) / 2.0;
            _TwaLastTs = tb;
        }

        /// <summary>
        /// <c>twa</c> only: the last sample the context saw (Redis <c>getLastSample</c>).
        /// </summary>
        /// <returns>Sample.</returns>
        public TimeSeriesSample GetLastSample()
        {
            return new TimeSeriesSample(_TwaPrevTs, _TwaPrevValue);
        }

        /// <summary>
        /// Write the context (compaction rule state, persisted with the rule).
        /// </summary>
        /// <param name="w">Writer.</param>
        public void WriteState(BinaryWriter w)
        {
            if (w == null) throw new ArgumentNullException(nameof(w));
            w.Write((byte)Type);
            w.Write(Reverse);
            w.Write(_Value);
            w.Write(_Ts);
            w.Write(_Fresh);
            w.Write(_AvgValue);
            w.Write(_AvgCount);
            w.Write(_AvgOverflow);
            w.Write(_Sum);
            w.Write(_Sum2);
            w.Write(_Count);
            w.Write(_Min);
            w.Write(_Max);
            w.Write(_TwaRes);
            w.Write(_TwaPrevTs);
            w.Write(_TwaPrevValue);
            w.Write(_TwaBucketStart);
            w.Write(_TwaBucketEnd);
            w.Write(_TwaFirstTs);
            w.Write(_TwaLastTs);
            w.Write(_TwaFirstBucket);
            w.Write(_TwaIteration);
        }

        /// <summary>
        /// Read a context written by <see cref="WriteState"/>.
        /// </summary>
        /// <param name="r">Reader.</param>
        /// <returns>Context.</returns>
        public static TimeSeriesAggregator ReadState(BinaryReader r)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            byte type = r.ReadByte();
            if (!Enum.IsDefined(typeof(TimeSeriesAggregationEnum), (int)type)) throw new InvalidDataException("Unknown aggregation type " + type + " in rule state.");
            TimeSeriesAggregator a = new TimeSeriesAggregator((TimeSeriesAggregationEnum)type, r.ReadBoolean());
            a._Value = r.ReadDouble();
            a._Ts = r.ReadInt64();
            a._Fresh = r.ReadBoolean();
            a._AvgValue = r.ReadDouble();
            a._AvgCount = r.ReadUInt64();
            a._AvgOverflow = r.ReadBoolean();
            a._Sum = r.ReadDouble();
            a._Sum2 = r.ReadDouble();
            a._Count = r.ReadUInt64();
            a._Min = r.ReadDouble();
            a._Max = r.ReadDouble();
            a._TwaRes = r.ReadDouble();
            a._TwaPrevTs = r.ReadInt64();
            a._TwaPrevValue = r.ReadDouble();
            a._TwaBucketStart = r.ReadInt64();
            a._TwaBucketEnd = r.ReadInt64();
            a._TwaFirstTs = r.ReadInt64();
            a._TwaLastTs = r.ReadInt64();
            a._TwaFirstBucket = r.ReadBoolean();
            a._TwaIteration = r.ReadInt64();
            return a;
        }

        #endregion

        #region Private-Methods

        private static Dictionary<string, TimeSeriesAggregationEnum> BuildNames()
        {
            Dictionary<string, TimeSeriesAggregationEnum> d = new Dictionary<string, TimeSeriesAggregationEnum>(StringComparer.Ordinal);
            foreach (TimeSeriesAggregationEnum t in Enum.GetValues(typeof(TimeSeriesAggregationEnum))) d[LowerName(t)] = t;
            return d;
        }

        private void AvgAdd(double value)
        {
            _AvgCount++;
            if (((_AvgValue < 0.0) == (value < 0.0) && Math.Abs(_AvgValue) > (Double.MaxValue - Math.Abs(value))) || _AvgOverflow)
            {
                double v = _AvgValue;
                if (_AvgOverflow) v *= ((double)(_AvgCount - 1) / _AvgCount);
                else v /= _AvgCount;
                v += value / _AvgCount;
                _AvgValue = v;
                _AvgOverflow = true;
            }
            else
            {
                _AvgValue += value;
            }
        }

        private static double Variance(double sum, double sum2, double count)
        {
            if (count == 0) return 0;
            return (sum2 - 2 * sum * sum / count + Math.Pow(sum / count, 2) * count) / count;
        }

        private double SampleVariance()
        {
            if (_Count == 0 || _Count == 1) return 0;
            return Variance(_Sum, _Sum2, _Count) * _Count / (_Count - 1);
        }

        private void TwaInit()
        {
            _TwaRes = 0;
            _TwaPrevTs = _Dc;
            _TwaPrevValue = _Dc;
            _TwaBucketStart = _Dc;
            _TwaBucketEnd = _Dc;
            _TwaFirstTs = _Dc;
            _TwaLastTs = _Dc;
            _TwaFirstBucket = true;
            _TwaIteration = 0;
        }

        private void TwaAdd(double value, long timestamp)
        {
            long t1 = _TwaPrevTs;
            long t2 = timestamp;
            double v1 = _TwaPrevValue;
            double v2 = value;
            if (Reverse)
            {
                long tt = t1;
                t1 = t2;
                t2 = tt;
                double vv = v1;
                v1 = v2;
                v2 = vv;
            }
            double deltaTime = unchecked((double)(ulong)(t2 - t1));
            double deltaVal = v2 - v1;
            long ta = _TwaBucketStart;
            if (_TwaIteration == 0)
            {
                if (!_TwaFirstBucket)
                {
                    _TwaFirstTs = ta;
                    double vab = v1 + (unchecked((double)(ulong)(ta - t1)) * deltaVal) / deltaTime;
                    if (!Reverse) _TwaRes += ((vab + v2) * unchecked((double)(ulong)(t2 - ta))) / 2.0;
                    else _TwaRes += ((vab + v1) * unchecked((double)(ulong)(ta - t1))) / 2.0;
                }
                else
                {
                    _TwaFirstTs = timestamp;
                }
            }
            else
            {
                _TwaRes += ((v1 + v2) * unchecked((double)(ulong)(t2 - t1))) / 2.0;
            }
            _TwaLastTs = timestamp;
            _TwaPrevTs = timestamp;
            _TwaPrevValue = value;
            _TwaIteration++;
        }

        #endregion
    }
}
