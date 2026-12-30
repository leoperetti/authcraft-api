CREATE PROCEDURE [dbo].[BackfillPaymentAttemptSellerAssociations]
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF EXISTS (
        SELECT 1
        FROM [dbo].[payment_attempts] AS attempt
        WHERE attempt.[seller_association_id] IS NULL
            AND (
                SELECT COUNT(*)
                FROM [dbo].[seller_accounts] AS seller
                WHERE seller.[tenant_id] = attempt.[tenant_id]
                    AND seller.[environment] = attempt.[environment]
                    AND seller.[provider_account_id] = attempt.[account_id]
            ) <> 1
    )
        OR EXISTS (
            SELECT 1
            FROM [dbo].[payment_attempts] AS attempt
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
        THROW 51022, 'Legacy payment attempts require one exact seller association per tenant, account and environment.', 1;

    UPDATE attempt
    SET attempt.[seller_association_id] = (
        SELECT seller.[id]
        FROM [dbo].[seller_accounts] AS seller
        WHERE seller.[tenant_id] = attempt.[tenant_id]
            AND seller.[environment] = attempt.[environment]
            AND seller.[provider_account_id] = attempt.[account_id]
    )
    FROM [dbo].[payment_attempts] AS attempt
    WHERE attempt.[seller_association_id] IS NULL;
END;
