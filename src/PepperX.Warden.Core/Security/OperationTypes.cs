namespace PepperX.Warden.Core.Security
{
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Operation wildcard expansion (W5.1): <see cref="OperationTypeEnum.All"/> is every concrete operation and
    /// <see cref="OperationTypeEnum.Write"/> is Create, Update, and Delete. Thread-safe.
    /// </summary>
    public static class OperationTypes
    {
        /// <summary>
        /// The concrete operations, in declaration order.
        /// </summary>
        public static IReadOnlyList<OperationTypeEnum> Concrete { get; } = new List<OperationTypeEnum>
        {
            OperationTypeEnum.Create,
            OperationTypeEnum.Read,
            OperationTypeEnum.Update,
            OperationTypeEnum.Delete,
            OperationTypeEnum.Execute,
            OperationTypeEnum.Admin
        };

        /// <summary>
        /// Expand one operation into the concrete operations it stands for.
        /// </summary>
        /// <param name="operation">Operation.</param>
        /// <returns>A new list. Never null or empty.</returns>
        public static List<OperationTypeEnum> Expand(OperationTypeEnum operation)
        {
            if (operation == OperationTypeEnum.All) return new List<OperationTypeEnum>(Concrete);
            if (operation == OperationTypeEnum.Write) return new List<OperationTypeEnum> { OperationTypeEnum.Create, OperationTypeEnum.Update, OperationTypeEnum.Delete };
            return new List<OperationTypeEnum> { operation };
        }

        /// <summary>
        /// Whether a list of granted operations covers one concrete operation.
        /// </summary>
        /// <param name="granted">Granted operations, possibly with wildcards.</param>
        /// <param name="concrete">A concrete operation.</param>
        /// <returns>True when covered.</returns>
        public static bool Covers(IEnumerable<OperationTypeEnum> granted, OperationTypeEnum concrete)
        {
            foreach (OperationTypeEnum g in granted)
            {
                if (g == OperationTypeEnum.All || g == concrete) return true;
                if (g == OperationTypeEnum.Write && (concrete == OperationTypeEnum.Create || concrete == OperationTypeEnum.Update || concrete == OperationTypeEnum.Delete)) return true;
            }

            return false;
        }
    }
}
