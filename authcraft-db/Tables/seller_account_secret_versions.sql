CREATE TABLE [dbo].[seller_account_secret_versions]
(
    [id] UNIQUEIDENTIFIER NOT NULL CONSTRAINT [PK_seller_account_secret_versions] PRIMARY KEY,
    [seller_association_id] UNIQUEIDENTIFIER NOT NULL,
    [webhook_secret_ref] NVARCHAR(MAX) NOT NULL,
    [webhook_secret_ref_hash] AS CONVERT(BINARY(32), HASHBYTES(N'SHA2_256', [webhook_secret_ref])) PERSISTED,
    [valid_from] DATETIMEOFFSET NOT NULL,
    [valid_until] DATETIMEOFFSET NULL,
    CONSTRAINT [FK_seller_secret_versions_accounts] FOREIGN KEY ([seller_association_id]) REFERENCES [dbo].[seller_accounts]([id]),
    CONSTRAINT [UQ_seller_secret_versions_reference] UNIQUE ([seller_association_id], [webhook_secret_ref_hash]),
    CONSTRAINT [CK_seller_secret_versions_ref] CHECK (LEN([webhook_secret_ref]) > 0),
    CONSTRAINT [CK_seller_secret_versions_window] CHECK ([valid_until] IS NULL OR [valid_until] > [valid_from]),
    CONSTRAINT [CK_seller_secret_versions_utc] CHECK (DATEPART(TZOFFSET, [valid_from]) = 0 AND ([valid_until] IS NULL OR DATEPART(TZOFFSET, [valid_until]) = 0))
);
GO
CREATE INDEX [IX_seller_secret_versions_valid] ON [dbo].[seller_account_secret_versions] ([seller_association_id], [valid_until]);
GO
