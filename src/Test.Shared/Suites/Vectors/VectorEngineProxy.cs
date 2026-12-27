namespace Test.Shared.Suites.Vectors
{
    using System;
    using System.Reflection;
    using PepperX.Core.DataTypes.Vectors;

    /// <summary>
    /// A <see cref="DispatchProxy"/> implementing <see cref="ITestVectorEngine"/>: vector set methods go to an in-test
    /// engine, every other <c>IDataTypeEngine</c> method throws.
    /// </summary>
    public class VectorEngineProxy : DispatchProxy
    {
        #region Private-Members

        private IVectorSetEngine? _Target = null;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Create a proxy over an engine.
        /// </summary>
        internal static ITestVectorEngine Create(IVectorSetEngine target)
        {
            ITestVectorEngine proxy = DispatchProxy.Create<ITestVectorEngine, VectorEngineProxy>();
            ((VectorEngineProxy)(object)proxy)._Target = target;
            return proxy;
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod == null) throw new ArgumentNullException(nameof(targetMethod));
            if (targetMethod.DeclaringType == typeof(IVectorSetEngine))
            {
                try
                {
                    return targetMethod.Invoke(_Target, args);
                }
                catch (TargetInvocationException e) when (e.InnerException != null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                    throw;
                }
            }
            // No file client caches anything here.
            if (targetMethod.Name == "get_CachingGrants") return null;
            throw new NotSupportedException(targetMethod.Name + " is not part of the vector set test engine.");
        }

        #endregion
    }
}
