CREATE TABLE [dbo].[seller_account_operations]
(
    [id] UNIQUEIDENTIFIER NOT NULL CONSTRAINT [PK_seller_account_operations] PRIMARY KEY,
    [tenant_id] BIGINT NOT NULL,
    [environment] NVARCHAR(32) NOT NULL,
    [request_hash] BINARY(32) NOT NULL,
    [seller_association_id] UNIQUEIDENTIFIER NOT NULL,
    [response_json] NVARCHAR(MAX) NOT NULL,
    [actor] NVARCHAR(256) NOT NULL,
    [completed_at] DATETIMEOFFSET NOT NULL,
    CONSTRAINT [FK_seller_account_operations_tenants] FOREIGN KEY ([tenant_id]) REFERENCES [dbo].[tenants]([id]),
    CONSTRAINT [FK_seller_account_operations_sellers] FOREIGN KEY ([seller_association_id]) REFERENCES [dbo].[seller_accounts]([id]),
    CONSTRAINT [UQ_seller_account_operations_tenant_environment_key] UNIQUE ([tenant_id], [environment], [id]),
    CONSTRAINT [CK_seller_account_operations_environment] CHECK ([environment] = N'production' OR [environment] = N'test'),
    CONSTRAINT [CK_seller_account_operations_actor] CHECK (LEN([actor]) > 0),
    CONSTRAINT [CK_seller_account_operations_response] CHECK (ISJSON([response_json]) = 1),
    CONSTRAINT [CK_seller_account_operations_utc] CHECK (DATEPART(TZOFFSET, [completed_at]) = 0)
);
