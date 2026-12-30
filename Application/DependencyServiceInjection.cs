using Microsoft.Extensions.DependencyInjection;
using Application.Interfaces;
using Application.Audit;
using Application.Services;

namespace Application
{
    public static class DependencyServiceInjection
    {
        public static IServiceCollection AddApplicationDependencies(this IServiceCollection services)
        {
            services.AddScoped<IAuthenticationService, AuthenticationService>();
            services.AddScoped<ILocalAuthService, LocalAuthenticationService>();
            services.AddScoped<IRoleService, RoleService>();
            services.AddScoped<ITenantService, TenantService>();
            services.AddScoped<IInvitationService, InvitationService>();
            services.AddScoped<IUserService, UserService>();
            services.AddScoped<IAuditService, AuditService>();
            services.AddScoped<PaymentAttemptService>();
            services.AddScoped<SellerAccountService>();
            services.AddSingleton<IEmailService, BrevoEmailService>();

            return services;
        }
    }
}
