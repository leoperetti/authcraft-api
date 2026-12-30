CREATE TABLE [dbo].[payment_notifications]
(
    [id] UNIQUEIDENTIFIER NOT NULL CONSTRAINT [PK_payment_notifications] PRIMARY KEY,
    [tenant_id] BIGINT NOT NULL,
    [payment_attempt_id] UNIQUEIDENTIFIER NULL,
    [delivery_id] NVARCHAR(MAX) NOT NULL,
    [delivery_id_hash] AS CONVERT(BINARY(32), HASHBYTES(N'SHA2_256', [delivery_id])) PERSISTED,
    [provider_payment_id] NVARCHAR(MAX) NOT NULL,
    [event_type] NVARCHAR(64) NULL,
    [received_at] DATETIMEOFFSET NOT NULL,
    [processed_at] DATETIMEOFFSET NULL,
    [processing_status] NVARCHAR(32) NOT NULL,
    [processing_error] NVARCHAR(MAX) NULL,
    [seller_association_id] UNIQUEIDENTIFIER NULL,
    CONSTRAINT [FK_payment_notifications_tenants] FOREIGN KEY ([tenant_id]) REFERENCES [dbo].[tenants]([id]),
    CONSTRAINT [FK_payment_notifications_attempts] FOREIGN KEY ([payment_attempt_id]) REFERENCES [dbo].[payment_attempts]([id]),
    CONSTRAINT [FK_payment_notifications_sellers] FOREIGN KEY ([seller_association_id]) REFERENCES [dbo].[seller_accounts]([id]),
    CONSTRAINT [CK_payment_notifications_status] CHECK ([processing_status] = N'failed' OR [processing_status] = N'processed' OR [processing_status] = N'pending'),
    CONSTRAINT [CK_payment_notifications_utc] CHECK (DATEPART(TZOFFSET, [received_at]) = 0 AND ([processed_at] IS NULL OR DATEPART(TZOFFSET, [processed_at]) = 0))
);
GO
CREATE INDEX [IX_payment_notifications_processing] ON [dbo].[payment_notifications] ([processing_status], [received_at]);
GO
CREATE UNIQUE INDEX [UX_payment_notifications_delivery_association]
    ON [dbo].[payment_notifications] ([tenant_id], [seller_association_id], [delivery_id_hash]);
GO
