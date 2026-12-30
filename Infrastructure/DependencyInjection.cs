using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Infrastructure.Data;
using Infrastructure.Repositories;
using Infrastructure.Configuration;
using Infrastructure.Health;
using Infrastructure.Payments;
using Infrastructure.Repositories.Payments;

namespace Infrastructure
{
    public static class DependencyInjection
    {
        public static IServiceCollection AddInfrastructure(
            this IServiceCollection services,
            IConfiguration configuration,
            string? connectionStringOverride = null,
            string environmentName = "Development")
        {
            var resolvedConnectionString = DatabaseConfiguration.ResolveAndValidate(
                configuration,
                connectionStringOverride,
                environmentName);

            services.AddDbContext<AppDbContext>(options =>
                options.UseSqlServer(resolvedConnectionString));

            // Repositories
            services.AddScoped<IIdentityRepository, IdentityRepository>();
            services.AddScoped<IRoleRepository, RoleRepository>();
            services.AddScoped<IProviderRepository, ProviderRepository>();
            services.AddScoped<IOAuthAccountRepository, OAuthAccountRepository>();
            services.AddScoped<ILocalAccountRepository, LocalAccountRepository>();
            services.AddScoped<IInvitationRepository, InvitationRepository>();
            services.AddScoped<ITenantRepository, TenantRepository>();
            services.AddScoped<IUnitOfWork, UnitOfWork>();
            services.AddScoped<IPasswordResetTokenRepository, PasswordResetTokenRepository>();
            services.AddScoped<DatabaseReadinessCheck.IChecker, DatabaseReadinessCheck>();
            var paymentOptions = configuration
                .GetSection(MercadoPagoOptions.SectionName)
                .Get<MercadoPagoOptions>() ?? new MercadoPagoOptions();
            ValidatePaymentOptions(paymentOptions, environmentName);
            services.AddSingleton(paymentOptions);
            services.AddSingleton(TimeProvider.System);
            services.AddScoped<IPaymentAttemptRepository, PaymentAttemptRepository>();
            services.AddScoped<IPaymentProviderResultRepository, PaymentProviderResultRepository>();
            services.AddScoped<IPaymentNotificationRepository, PaymentNotificationRepository>();
            services.AddScoped<IPaymentVerificationRepository, PaymentVerificationRepository>();
            services.AddScoped<SellerAccountRepository.IRepository, SellerAccountRepository>();
            services.AddScoped<SellerAccountOperationRepository.IRepository, SellerAccountOperationRepository>();
            services.AddScoped<SellerAccountSecretVersionRepository.IRepository, SellerAccountSecretVersionRepository>();
            services.AddSingleton<SellerAccountSecretStore.IStore>(_ =>
                SellerAccountSecretStore.ForConfiguration(configuration, environmentName));
            services.AddSingleton(
                configuration.GetSection(SellerAccountAdministrationOptions.SectionName)
                    .Get<SellerAccountAdministrationOptions>()
                    ?? new SellerAccountAdministrationOptions());
            services.AddHttpClient<IMercadoPagoClient, MercadoPagoClient>();
            services.AddHttpClient<MercadoPagoAccountValidator.IValidator, MercadoPagoAccountValidator>();
            services.AddScoped<SellerAccountCredentialResolver>();
            services.AddScoped<PaymentRecoveryWorker>();
            services.AddScoped<MercadoPagoWebhookProcessor>();
            services.AddHostedService<PaymentRecoveryBackgroundService>();
            // Email service: registered in Application layer implementation (if desired)

            return services;
        }

        private static void ValidatePaymentOptions(
            MercadoPagoOptions options, string environmentName)
        {
            if (options.Enabled)
            {
                if (!string.Equals(options.Environment, "test", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(options.Environment, "production", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "MercadoPago:Environment debe ser 'test' o 'production'.");
                }

                if (!Uri.TryCreate(options.NotificationUrl, UriKind.Absolute, out var notificationUri) ||
                    notificationUri.Scheme != Uri.UriSchemeHttps)
                {
                    throw new InvalidOperationException(
                        $"MercadoPago está habilitado para {environmentName}, pero falta una NotificationUrl HTTPS.");
                }

                var hasLegacyService = !string.IsNullOrWhiteSpace(options.ServiceSecret);
                if (hasLegacyService && options.ServiceSecret.Length < 32)
                {
                    throw new InvalidOperationException(
                        "MercadoPago:ServiceSecret debe contener al menos 32 caracteres.");
                }
                if (!hasLegacyService && options.ServiceIdentities.Count == 0)
                {
                    throw new InvalidOperationException(
                        "MercadoPago está habilitado, pero no hay identidades de servicio configuradas.");
                }

                var legacyValues = new[]
                {
                    options.AccessToken,
                    options.AccountId,
                    options.ReturnUrl
                };
                var hasAnyLegacyValue = legacyValues.Any(
                    value => !string.IsNullOrWhiteSpace(value));
                var hasCompleteLegacyValue = legacyValues.All(
                    value => !string.IsNullOrWhiteSpace(value));
                if (hasAnyLegacyValue &&
                    (!hasCompleteLegacyValue ||
                     options.TenantId <= 0 ||
                     !Uri.TryCreate(options.ReturnUrl, UriKind.Absolute, out var returnUri) ||
                     returnUri.Scheme != Uri.UriSchemeHttps))
                {
                    throw new InvalidOperationException(
                        "La configuración legado de MercadoPago está incompleta o contiene una ReturnUrl no HTTPS.");
                }

                foreach (var identity in options.ServiceIdentities)
                {
                    if (string.IsNullOrWhiteSpace(identity.Subject) ||
                        identity.Secret.Length < 32 ||
                        identity.TenantId <= 0 ||
                        identity.Environment is not ("test" or "production"))
                    {
                        throw new InvalidOperationException(
                            "Cada identidad de servicio debe tener sujeto, secreto, tenant y entorno válidos.");
                    }
                }
            }
        }
    }
}
