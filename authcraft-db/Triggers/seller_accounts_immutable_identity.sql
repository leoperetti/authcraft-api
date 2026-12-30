CREATE TRIGGER [dbo].[TR_seller_accounts_immutable_identity]
ON [dbo].[seller_accounts]
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE([id]) OR EXISTS (
        SELECT 1
        FROM inserted AS current_row
        INNER JOIN deleted AS previous_row ON previous_row.[id] = current_row.[id]
        WHERE current_row.[tenant_id] <> previous_row.[tenant_id]
            OR CONVERT(VARBINARY(MAX), current_row.[environment]) <> CONVERT(VARBINARY(MAX), previous_row.[environment])
            OR CONVERT(VARBINARY(MAX), current_row.[provider_account_id]) <> CONVERT(VARBINARY(MAX), previous_row.[provider_account_id])
    )
        THROW 51020, 'Seller account identity cannot be changed.', 1;
END;
