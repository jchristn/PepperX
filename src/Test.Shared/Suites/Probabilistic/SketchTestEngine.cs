namespace Test.Shared.Suites.Probabilistic
{
    using System;
    using System.Reflection;
    using System.Runtime.ExceptionServices;
    using PepperX.Core.DataTypes.Probabilistic;

    /// <summary>
    /// A proxy implementing <see cref="ISketchTestEngine"/>: the family methods go to a <see cref="SketchHarness"/>,
    /// every general engine method throws <see cref="NotSupportedException"/>.
    /// </summary>
    public class SketchTestEngine : DispatchProxy
    {
        #region Private-Members

        private object? _Harness = null;

        #endregion

        #region Internal-Methods

        internal static ISketchTestEngine Create(SketchHarness harness)
        {
            ISketchTestEngine proxy = DispatchProxy.Create<ISketchTestEngine, SketchTestEngine>();
            ((SketchTestEngine)(object)proxy)._Harness = harness;
            return proxy;
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod == null) throw new ArgumentNullException(nameof(targetMethod));
            Type? declaring = targetMethod.DeclaringType;
            if (declaring == typeof(IBloomEngine) || declaring == typeof(ICuckooEngine) || declaring == typeof(ICountMinEngine)
                || declaring == typeof(ITopKEngine) || declaring == typeof(ITDigestEngine))
            {
                try
                {
                    return targetMethod.Invoke(_Harness, args);
                }
                catch (TargetInvocationException e) when (e.InnerException != null)
                {
                    ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                    throw;
                }
            }
            // No file client caches anything here.
            if (targetMethod.Name == "get_CachingGrants") return null;
            throw new NotSupportedException(targetMethod.Name + " is not part of the probabilistic test engine.");
        }

        #endregion
    }
}
