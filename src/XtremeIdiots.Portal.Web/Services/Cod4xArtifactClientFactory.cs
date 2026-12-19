using Azure.Identity;
using Azure.Storage.Blobs;

namespace XtremeIdiots.Portal.Web.Services;

public interface ICod4xArtifactClientFactory
{
    BlobContainerClient Create(Uri containerUri, string? managedIdentityClientId);
}

public sealed class Cod4xArtifactClientFactory : ICod4xArtifactClientFactory
{
    public BlobContainerClient Create(Uri containerUri, string? managedIdentityClientId)
    {
        var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
        {
            ManagedIdentityClientId = managedIdentityClientId
        });
        return new BlobContainerClient(containerUri, credential);
    }
}
