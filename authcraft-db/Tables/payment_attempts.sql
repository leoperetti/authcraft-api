CREATE TABLE [dbo].[payment_attempts]
(
    [id] UNIQUEIDENTIFIER NOT NULL CONSTRAINT [PK_payment_attempts] PRIMARY KEY,
    [tenant_id] BIGINT NOT NULL,
    [consumer_reference] UNIQUEIDENTIFIER NOT NULL,
    [amount] DECIMAL(18,2) NOT NULL,
    [currency] CHAR(3) NOT NULL,
    [environment] NVARCHAR(32) NOT NULL,
    [account_id] NVARCHAR(128) NOT NULL,
    [provider_preference_id] NVARCHAR(MAX) NULL,
    [checkout_url] NVARCHAR(MAX) NULL,
    [state] NVARCHAR(32) NOT NULL,
    [created_at] DATETIMEOFFSET NOT NULL,
    [updated_at] DATETIMEOFFSET NOT NULL,
    [recovery_status] NVARCHAR(16) NOT NULL CONSTRAINT [DF_payment_attempts_recovery_status] DEFAULT N'incomplete',
    [last_verified_at] DATETIMEOFFSET NULL,
    [next_recovery_at] DATETIMEOFFSET NOT NULL,
    [failure_started_at] DATETIMEOFFSET NULL,
    [consecutive_failures] INT NOT NULL CONSTRAINT [DF_payment_attempts_failures] DEFAULT 0,
    [last_coverage_error] NVARCHAR(MAX) NULL,
    [acknowledged_provider_payment_id] NVARCHAR(MAX) NULL,
    [acknowledged_by] NVARCHAR(256) NULL,
    [acknowledged_at] DATETIMEOFFSET NULL,
    [row_version] ROWVERSION NOT NULL,
    [seller_association_id] UNIQUEIDENTIFIER NULL,
    CONSTRAINT [FK_payment_attempts_tenants] FOREIGN KEY ([tenant_id]) REFERENCES [dbo].[tenants]([id]),
    CONSTRAINT [FK_payment_attempts_seller_accounts] FOREIGN KEY ([seller_association_id]) REFERENCES [dbo].[seller_accounts]([id]),
    CONSTRAINT [UQ_payment_attempts_tenant_consumer] UNIQUE ([tenant_id], [consumer_reference]),
    CONSTRAINT [CK_payment_attempts_amount] CHECK ([amount] > 0),
    CONSTRAINT [CK_payment_attempts_currency] CHECK ([currency] LIKE N'[A-Z][A-Z][A-Z]'),
    CONSTRAINT [CK_payment_attempts_state] CHECK ([state] = N'review' OR [state] = N'creation_unknown' OR [state] = N'cancelled' OR [state] = N'rejected' OR [state] = N'approved' OR [state] = N'open' OR [state] = N'creating'),
    CONSTRAINT [CK_payment_attempts_recovery_status] CHECK ([recovery_status] = N'failed' OR [recovery_status] = N'incomplete' OR [recovery_status] = N'complete'),
    CONSTRAINT [CK_payment_attempts_utc] CHECK (DATEPART(TZOFFSET, [created_at]) = 0 AND DATEPART(TZOFFSET, [updated_at]) = 0 AND ([last_verified_at] IS NULL OR DATEPART(TZOFFSET, [last_verified_at]) = 0) AND DATEPART(TZOFFSET, [next_recovery_at]) = 0 AND ([failure_started_at] IS NULL OR DATEPART(TZOFFSET, [failure_started_at]) = 0) AND ([acknowledged_at] IS NULL OR DATEPART(TZOFFSET, [acknowledged_at]) = 0)),
    CONSTRAINT [CK_payment_attempts_failures] CHECK ([consecutive_failures] >= 0),
    CONSTRAINT [CK_payment_attempts_ack] CHECK (([acknowledged_at] IS NULL AND [acknowledged_by] IS NULL AND [acknowledged_provider_payment_id] IS NULL) OR ([acknowledged_at] IS NOT NULL AND [acknowledged_by] IS NOT NULL AND [acknowledged_provider_payment_id] IS NOT NULL))
);
GO
CREATE INDEX [IX_payment_attempts_tenant_next] ON [dbo].[payment_attempts] ([tenant_id], [next_recovery_at]);
GO
