CREATE TRIGGER [dbo].[TR_payment_attempts_seller_association]
ON [dbo].[payment_attempts]
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE([seller_association_id]) AND EXISTS (
        SELECT 1
        FROM inserted AS current_row
        INNER JOIN deleted AS previous_row ON previous_row.[id] = current_row.[id]
        WHERE previous_row.[seller_association_id] IS NOT NULL
            AND ISNULL(current_row.[seller_association_id], N'00000000-0000-0000-0000-000000000000')
                <> previous_row.[seller_association_id]
    )
        THROW 51021, 'A payment attempt cannot change its seller association.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted AS attempt
        LEFT JOIN [dbo].[seller_accounts] AS seller
            ON seller.[id] = attempt.[seller_association_id]
        WHERE attempt.[seller_association_id] IS NOT NULL
            AND (
                seller.[id] IS NULL
                OR seller.[tenant_id] <> attempt.[tenant_id]
                OR seller.[environment] <> attempt.[environment]
                OR seller.[provider_account_id] <> attempt.[account_id]
            )
    )
        THROW 51023, 'Payment attempt seller association does not match its scope.', 1;
END;
