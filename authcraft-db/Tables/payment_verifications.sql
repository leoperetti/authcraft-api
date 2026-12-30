CREATE TABLE [dbo].[payment_verifications]
(
    [id] UNIQUEIDENTIFIER NOT NULL CONSTRAINT [PK_payment_verifications] PRIMARY KEY,
    [payment_attempt_id] UNIQUEIDENTIFIER NOT NULL,
    [tenant_id] BIGINT NOT NULL,
    [account_id] NVARCHAR(128) NOT NULL,
    [environment] NVARCHAR(32) NOT NULL,
    [outcome] NVARCHAR(16) NOT NULL,
    [recovery_status] NVARCHAR(16) NOT NULL,
    [verified_at] DATETIMEOFFSET NOT NULL,
    [last_verified_at] DATETIMEOFFSET NULL,
    [associated_references] NVARCHAR(MAX) NOT NULL,
    [evidence] NVARCHAR(MAX) NOT NULL,
    CONSTRAINT [FK_payment_verifications_attempts] FOREIGN KEY ([payment_attempt_id]) REFERENCES [dbo].[payment_attempts]([id]) ON DELETE CASCADE,
    CONSTRAINT [FK_payment_verifications_tenants] FOREIGN KEY ([tenant_id]) REFERENCES [dbo].[tenants]([id]),
    CONSTRAINT [CK_payment_verifications_outcome] CHECK ([outcome] = N'unverified' OR [outcome] = N'pending' OR [outcome] = N'approved'),
    CONSTRAINT [CK_payment_verifications_recovery] CHECK ([recovery_status] = N'failed' OR [recovery_status] = N'incomplete' OR [recovery_status] = N'complete'),
    CONSTRAINT [CK_payment_verifications_evidence] CHECK (LEN([associated_references]) > 0 AND LEN([evidence]) > 0),
    CONSTRAINT [CK_payment_verifications_utc] CHECK (DATEPART(TZOFFSET, [verified_at]) = 0 AND ([last_verified_at] IS NULL OR DATEPART(TZOFFSET, [last_verified_at]) = 0))
);
GO
CREATE INDEX [IX_payment_verifications_attempt] ON [dbo].[payment_verifications] ([payment_attempt_id], [verified_at]);
GO
