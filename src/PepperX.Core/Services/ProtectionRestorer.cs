namespace PepperX.Core.Services
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Models;
    using PepperX.Core.Storage;

    /// <summary>
    /// Gives a container that was made again the protection that its manifest says.
    /// </summary>
    internal static class ProtectionRestorer
    {
        internal static async Task RestoreAsync(IMetadataDatabaseDriver db, ContainerManifest manifest, List<string>? problems, CancellationToken token)
        {
            if (db.StorageCluster == null || (manifest.ProtectionPolicyId == null && !manifest.Volatile)) return;
            Container? container = await db.Containers.ReadByIdAsync(manifest.Id, token).ConfigureAwait(false);
            if (container == null || container.ProtectionPolicyId != null || container.Volatile) return;
            string? policyId = manifest.ProtectionPolicyId;
            if (policyId != null && !(await db.StorageCluster.ReadStateAsync(token).ConfigureAwait(false)).Policies.Exists(policy => policy.Id == policyId))
            {
                ProtectionPolicy? policy = manifest.ProtectionPolicy;
                if (policy != null) policy.IsDefault = false;
                if (policy == null || !await db.StorageCluster.CreatePolicyAsync(policy, token).ConfigureAwait(false))
                {
                    problems?.Add("Container " + manifest.Name + " had protection policy " + policyId + (policy == null ? ", which is gone" : ", whose name '" + policy.Name + "' is taken by another one") + ". It follows the default policy now.");
                    policyId = null;
                }
            }
            await db.StorageCluster.SetContainerProtectionAsync(manifest.Id, policyId, manifest.Volatile, token).ConfigureAwait(false);
            await db.StorageCluster.NotifyAsync(token).ConfigureAwait(false);
        }
    }
}
