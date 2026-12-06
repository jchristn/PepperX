namespace Test.Shared.Suites.Vectors
{
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Vectors;

    /// <summary>
    /// An engine that is both an <see cref="IDataTypeEngine"/> (what commands execute against) and an
    /// <see cref="IVectorSetEngine"/>, until the vector family is composed into <see cref="IDataTypeEngine"/> (M11D-02).
    /// Implemented by <see cref="VectorEngineProxy"/>.
    /// </summary>
    public interface ITestVectorEngine : IDataTypeEngine, IVectorSetEngine
    {
    }
}
