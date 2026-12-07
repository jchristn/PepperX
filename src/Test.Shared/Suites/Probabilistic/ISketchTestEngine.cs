namespace Test.Shared.Suites.Probabilistic
{
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Probabilistic;

    /// <summary>
    /// The engine shape the probabilistic parsers expect after M11B-03: the general engine plus the five family
    /// interfaces. Used only by the test proxy.
    /// </summary>
    public interface ISketchTestEngine : IDataTypeEngine, IBloomEngine, ICuckooEngine, ICountMinEngine, ITopKEngine, ITDigestEngine
    {
    }
}
