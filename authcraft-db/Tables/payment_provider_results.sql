CREATE TABLE [dbo].[payment_provider_results]
(
    [id] UNIQUEIDENTIFIER NOT NULL CONSTRAINT [PK_payment_provider_results] PRIMARY KEY,
    [payment_attempt_id] UNIQUEIDENTIFIER NOT NULL,
    [tenant_id] BIGINT NOT NULL,
    [account_id] NVARCHAR(128) NOT NULL,
    [environment] NVARCHAR(32) NOT NULL,
    [provider_payment_id] NVARCHAR(MAX) NOT NULL,
    [provider_payment_id_hash] AS CONVERT(BINARY(32), HASHBYTES(N'SHA2_256', [provider_payment_id])) PERSISTED,
    [status] NVARCHAR(32) NOT NULL,
    [status_detail] NVARCHAR(MAX) NULL,
    [amount] DECIMAL(18,2) NOT NULL,
    [refunded_amount] DECIMAL(18,2) NULL,
    [currency] CHAR(3) NOT NULL,
    [updated_at] DATETIMEOFFSET NOT NULL,
    [verified_at] DATETIMEOFFSET NOT NULL,
    [verification_evidence] NVARCHAR(MAX) NOT NULL,
    CONSTRAINT [FK_payment_results_attempts] FOREIGN KEY ([payment_attempt_id]) REFERENCES [dbo].[payment_attempts]([id]) ON DELETE CASCADE,
    CONSTRAINT [FK_payment_results_tenants] FOREIGN KEY ([tenant_id]) REFERENCES [dbo].[tenants]([id]),
    CONSTRAINT [UQ_payment_results_provider] UNIQUE ([environment], [account_id], [provider_payment_id_hash]),
    CONSTRAINT [CK_payment_results_amount] CHECK ([amount] > 0),
    CONSTRAINT [CK_payment_results_refunded] CHECK ([refunded_amount] IS NULL OR ([refunded_amount] >= 0 AND [refunded_amount] <= [amount])),
    CONSTRAINT [CK_payment_results_currency] CHECK ([currency] LIKE N'[A-Z][A-Z][A-Z]'),
    CONSTRAINT [CK_payment_results_utc] CHECK (DATEPART(TZOFFSET, [updated_at]) = 0 AND DATEPART(TZOFFSET, [verified_at]) = 0),
    CONSTRAINT [CK_payment_results_evidence] CHECK (LEN([verification_evidence]) > 0)
);
GO
CREATE INDEX [IX_payment_results_attempt] ON [dbo].[payment_provider_results] ([payment_attempt_id], [updated_at]);
GO
