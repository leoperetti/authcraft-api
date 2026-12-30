ALTER TABLE [dbo].[invitations] WITH CHECK CHECK CONSTRAINT [FK_invitations_accepted_identity];
ALTER TABLE [dbo].[invitations] WITH CHECK CHECK CONSTRAINT [CK_invitations_purpose];
ALTER TABLE [dbo].[invitations] WITH CHECK CHECK CONSTRAINT [CK_invitations_registered_dni];
ALTER TABLE [dbo].[invitations] WITH CHECK CHECK CONSTRAINT [CK_invitations_student_dni];
ALTER TABLE [dbo].[invitations] WITH CHECK CHECK CONSTRAINT [CK_invitations_student_profile];
ALTER TABLE [dbo].[memberships] WITH CHECK CHECK CONSTRAINT [CK_memberships_status];
ALTER TABLE [dbo].[tenants] WITH CHECK CHECK CONSTRAINT [CK_tenants_status];
ALTER TABLE [dbo].[payment_attempts] WITH CHECK CHECK CONSTRAINT [FK_payment_attempts_tenants];
ALTER TABLE [dbo].[payment_attempts] WITH CHECK CHECK CONSTRAINT [FK_payment_attempts_seller_accounts];
ALTER TABLE [dbo].[payment_attempts] WITH CHECK CHECK CONSTRAINT [CK_payment_attempts_amount];
ALTER TABLE [dbo].[payment_attempts] WITH CHECK CHECK CONSTRAINT [CK_payment_attempts_currency];
ALTER TABLE [dbo].[payment_attempts] WITH CHECK CHECK CONSTRAINT [CK_payment_attempts_state];
ALTER TABLE [dbo].[payment_attempts] WITH CHECK CHECK CONSTRAINT [CK_payment_attempts_recovery_status];
ALTER TABLE [dbo].[payment_attempts] WITH CHECK CHECK CONSTRAINT [CK_payment_attempts_failures];
ALTER TABLE [dbo].[payment_attempts] WITH CHECK CHECK CONSTRAINT [CK_payment_attempts_ack];
ALTER TABLE [dbo].[payment_attempts] WITH CHECK CHECK CONSTRAINT [CK_payment_attempts_utc];
ALTER TABLE [dbo].[payment_provider_results] WITH CHECK CHECK CONSTRAINT [FK_payment_results_attempts];
ALTER TABLE [dbo].[payment_provider_results] WITH CHECK CHECK CONSTRAINT [FK_payment_results_tenants];
ALTER TABLE [dbo].[payment_provider_results] WITH CHECK CHECK CONSTRAINT [CK_payment_results_amount];
ALTER TABLE [dbo].[payment_provider_results] WITH CHECK CHECK CONSTRAINT [CK_payment_results_refunded];
ALTER TABLE [dbo].[payment_provider_results] WITH CHECK CHECK CONSTRAINT [CK_payment_results_currency];
ALTER TABLE [dbo].[payment_provider_results] WITH CHECK CHECK CONSTRAINT [CK_payment_results_evidence];
ALTER TABLE [dbo].[payment_provider_results] WITH CHECK CHECK CONSTRAINT [CK_payment_results_utc];
ALTER TABLE [dbo].[payment_notifications] WITH CHECK CHECK CONSTRAINT [FK_payment_notifications_tenants];
ALTER TABLE [dbo].[payment_notifications] WITH CHECK CHECK CONSTRAINT [FK_payment_notifications_attempts];
ALTER TABLE [dbo].[payment_notifications] WITH CHECK CHECK CONSTRAINT [FK_payment_notifications_sellers];
ALTER TABLE [dbo].[payment_notifications] WITH CHECK CHECK CONSTRAINT [CK_payment_notifications_status];
ALTER TABLE [dbo].[payment_notifications] WITH CHECK CHECK CONSTRAINT [CK_payment_notifications_utc];
ALTER TABLE [dbo].[payment_verifications] WITH CHECK CHECK CONSTRAINT [FK_payment_verifications_attempts];
ALTER TABLE [dbo].[payment_verifications] WITH CHECK CHECK CONSTRAINT [FK_payment_verifications_tenants];
ALTER TABLE [dbo].[payment_verifications] WITH CHECK CHECK CONSTRAINT [CK_payment_verifications_outcome];
ALTER TABLE [dbo].[payment_verifications] WITH CHECK CHECK CONSTRAINT [CK_payment_verifications_recovery];
ALTER TABLE [dbo].[payment_verifications] WITH CHECK CHECK CONSTRAINT [CK_payment_verifications_evidence];
ALTER TABLE [dbo].[payment_verifications] WITH CHECK CHECK CONSTRAINT [CK_payment_verifications_utc];
ALTER TABLE [dbo].[seller_accounts] WITH CHECK CHECK CONSTRAINT [FK_seller_accounts_tenants];
ALTER TABLE [dbo].[seller_accounts] WITH CHECK CHECK CONSTRAINT [CK_seller_accounts_environment];
ALTER TABLE [dbo].[seller_accounts] WITH CHECK CHECK CONSTRAINT [CK_seller_accounts_status];
ALTER TABLE [dbo].[seller_accounts] WITH CHECK CHECK CONSTRAINT [CK_seller_accounts_provider];
ALTER TABLE [dbo].[seller_accounts] WITH CHECK CHECK CONSTRAINT [CK_seller_accounts_actor];
ALTER TABLE [dbo].[seller_accounts] WITH CHECK CHECK CONSTRAINT [CK_seller_accounts_secret_refs];
ALTER TABLE [dbo].[seller_accounts] WITH CHECK CHECK CONSTRAINT [CK_seller_accounts_return_url];
ALTER TABLE [dbo].[seller_accounts] WITH CHECK CHECK CONSTRAINT [CK_seller_accounts_utc];
ALTER TABLE [dbo].[seller_accounts] WITH CHECK CHECK CONSTRAINT [CK_seller_accounts_updated_utc];
ALTER TABLE [dbo].[seller_accounts] WITH CHECK CHECK CONSTRAINT [CK_seller_accounts_version];
ALTER TABLE [dbo].[seller_account_operations] WITH CHECK CHECK CONSTRAINT [FK_seller_account_operations_tenants];
ALTER TABLE [dbo].[seller_account_operations] WITH CHECK CHECK CONSTRAINT [FK_seller_account_operations_sellers];
ALTER TABLE [dbo].[seller_account_operations] WITH CHECK CHECK CONSTRAINT [CK_seller_account_operations_environment];
ALTER TABLE [dbo].[seller_account_operations] WITH CHECK CHECK CONSTRAINT [CK_seller_account_operations_actor];
ALTER TABLE [dbo].[seller_account_operations] WITH CHECK CHECK CONSTRAINT [CK_seller_account_operations_response];
ALTER TABLE [dbo].[seller_account_operations] WITH CHECK CHECK CONSTRAINT [CK_seller_account_operations_utc];
ALTER TABLE [dbo].[seller_account_secret_versions] WITH CHECK CHECK CONSTRAINT [FK_seller_secret_versions_accounts];
ALTER TABLE [dbo].[seller_account_secret_versions] WITH CHECK CHECK CONSTRAINT [CK_seller_secret_versions_ref];
ALTER TABLE [dbo].[seller_account_secret_versions] WITH CHECK CHECK CONSTRAINT [CK_seller_secret_versions_window];
ALTER TABLE [dbo].[seller_account_secret_versions] WITH CHECK CHECK CONSTRAINT [CK_seller_secret_versions_utc];

IF EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE schema_id = SCHEMA_ID(N'dbo')
        AND name IN (
            N'CK_invitations_purpose', N'CK_invitations_registered_dni',
            N'CK_invitations_student_dni', N'CK_invitations_student_profile',
            N'CK_memberships_status', N'CK_tenants_status',
            N'CK_payment_attempts_amount', N'CK_payment_attempts_currency',
            N'CK_payment_attempts_state', N'CK_payment_attempts_recovery_status',
            N'CK_payment_attempts_failures', N'CK_payment_attempts_ack',
            N'CK_payment_attempts_utc',
            N'CK_payment_results_amount', N'CK_payment_results_refunded',
            N'CK_payment_results_currency', N'CK_payment_results_evidence', N'CK_payment_results_utc',
            N'CK_payment_notifications_status', N'CK_payment_notifications_utc',
            N'CK_payment_verifications_outcome', N'CK_payment_verifications_recovery',
            N'CK_payment_verifications_evidence', N'CK_payment_verifications_utc',
            N'CK_seller_accounts_environment', N'CK_seller_accounts_status',
            N'CK_seller_accounts_provider', N'CK_seller_accounts_actor',
            N'CK_seller_accounts_secret_refs', N'CK_seller_accounts_return_url',
            N'CK_seller_accounts_utc', N'CK_seller_accounts_updated_utc', N'CK_seller_accounts_version',
            N'CK_seller_account_operations_environment', N'CK_seller_account_operations_actor',
            N'CK_seller_account_operations_response', N'CK_seller_account_operations_utc',
            N'CK_seller_secret_versions_ref', N'CK_seller_secret_versions_window',
            N'CK_seller_secret_versions_utc')
        AND (is_disabled = 1 OR is_not_trusted = 1))
    OR EXISTS (
        SELECT 1 FROM sys.foreign_keys
        WHERE parent_object_id = OBJECT_ID(N'dbo.invitations')
            AND name = N'FK_invitations_accepted_identity'
            AND (is_disabled = 1 OR is_not_trusted = 1))
    OR EXISTS (
        SELECT 1 FROM sys.foreign_keys
        WHERE name IN (
            N'FK_payment_attempts_tenants', N'FK_payment_attempts_seller_accounts', N'FK_payment_results_attempts',
            N'FK_payment_results_tenants', N'FK_payment_notifications_tenants',
            N'FK_payment_notifications_attempts', N'FK_payment_notifications_sellers', N'FK_payment_verifications_attempts',
            N'FK_payment_verifications_tenants', N'FK_seller_accounts_tenants',
            N'FK_seller_account_operations_tenants', N'FK_seller_account_operations_sellers',
            N'FK_seller_secret_versions_accounts')
            AND (is_disabled = 1 OR is_not_trusted = 1))
BEGIN
    THROW 51000, 'Reviewed deployment constraints must be enabled and trusted.', 1;
END;
