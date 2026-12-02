using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Configuration;

namespace OrderIntake.Infrastructure.Messaging;

/// <summary>
/// Builds the worker-side <see cref="ServiceBusClient"/> from the same <c>ServiceBus</c> configuration the
/// trigger uses, so both sides always point at the same namespace:
/// <list type="bullet">
/// <item><c>ServiceBus</c> = connection string (local emulator only).</item>
/// <item><c>ServiceBus__fullyQualifiedNamespace</c> (+ optional <c>ServiceBus__clientId</c> for a user-assigned
/// managed identity) in Azure: Entra ID auth, no secrets.</item>
/// </list>
/// </summary>
public static class ServiceBusClientFactory
{
    public const string SectionName = "ServiceBus";

    public static ServiceBusClient Create(IConfigurationSection section)
    {
        ArgumentNullException.ThrowIfNull(section);

        if (!string.IsNullOrWhiteSpace(section.Value))
        {
            return new ServiceBusClient(section.Value);
        }

        var fullyQualifiedNamespace = section["fullyQualifiedNamespace"];
        if (string.IsNullOrWhiteSpace(fullyQualifiedNamespace))
        {
            throw new InvalidOperationException(
                $"Service Bus is not configured. Set '{SectionName}__fullyQualifiedNamespace' (Azure, managed identity) " +
                $"or '{SectionName}' to a connection string (local emulator).");
        }

        var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
        {
            ManagedIdentityClientId = section["clientId"],
        });

        return new ServiceBusClient(fullyQualifiedNamespace, credential);
    }
}
