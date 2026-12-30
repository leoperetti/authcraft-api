CREATE TABLE [dbo].[seller_accounts]
(
    [id] UNIQUEIDENTIFIER NOT NULL CONSTRAINT [PK_seller_accounts] PRIMARY KEY,
    [tenant_id] BIGINT NOT NULL,
    [environment] NVARCHAR(32) NOT NULL,
    [provider_account_id] NVARCHAR(MAX) NOT NULL,
    [provider_account_id_hash] AS CONVERT(BINARY(32), HASHBYTES(N'SHA2_256', [provider_account_id])) PERSISTED,
    [status] NVARCHAR(16) NOT NULL,
    [created_at] DATETIMEOFFSET NOT NULL,
    [created_by] NVARCHAR(256) NOT NULL,
    [access_token_secret_ref] NVARCHAR(MAX) NOT NULL,
    [webhook_secret_ref] NVARCHAR(MAX) NOT NULL,
    [webhook_route_key] UNIQUEIDENTIFIER NOT NULL,
    [return_url] NVARCHAR(MAX) NOT NULL,
    [row_version] ROWVERSION NOT NULL,
    [version] INT NOT NULL CONSTRAINT [DF_seller_accounts_version] DEFAULT 1,
    [updated_at] DATETIMEOFFSET NOT NULL CONSTRAINT [DF_seller_accounts_updated_at] DEFAULT (SYSDATETIMEOFFSET() AT TIME ZONE 'UTC'),
    CONSTRAINT [FK_seller_accounts_tenants] FOREIGN KEY ([tenant_id]) REFERENCES [dbo].[tenants]([id]),
    CONSTRAINT [UQ_seller_accounts_environment_provider] UNIQUE ([environment], [provider_account_id_hash]),
    CONSTRAINT [UQ_seller_accounts_webhook_route] UNIQUE ([webhook_route_key]),
    CONSTRAINT [CK_seller_accounts_environment] CHECK ([environment] = N'production' OR [environment] = N'test'),
    CONSTRAINT [CK_seller_accounts_status] CHECK ([status] = N'retained' OR [status] = N'active'),
    CONSTRAINT [CK_seller_accounts_provider] CHECK (LEN([provider_account_id]) > 0),
    CONSTRAINT [CK_seller_accounts_actor] CHECK (LEN([created_by]) > 0),
    CONSTRAINT [CK_seller_accounts_secret_refs] CHECK (LEN([access_token_secret_ref]) > 0 AND LEN([webhook_secret_ref]) > 0),
    CONSTRAINT [CK_seller_accounts_return_url] CHECK (LEFT([return_url], (8)) = N'https://' AND LEN([return_url]) > (8)),
    CONSTRAINT [CK_seller_accounts_utc] CHECK (DATEPART(TZOFFSET, [created_at]) = 0),
    CONSTRAINT [CK_seller_accounts_updated_utc] CHECK (DATEPART(TZOFFSET, [updated_at]) = 0),
    CONSTRAINT [CK_seller_accounts_version] CHECK ([version] > 0)
);
GO
CREATE UNIQUE INDEX [UX_seller_accounts_active_tenant_environment]
    ON [dbo].[seller_accounts] ([tenant_id], [environment]) WHERE [status] = N'active';
GO
