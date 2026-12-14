namespace AiPos.Domain.Enums;

public enum SaleStatus
{
    Held = 0,
    Completed = 1,
    Voided = 2,
    PartiallyReturned = 3,
    Returned = 4
}

public enum PaymentMethod
{
    Cash = 0,
    Card = 1,
    MobileWallet = 2,   // JazzCash, Easypaisa...
    BankTransfer = 3,
    GiftCard = 4,
    StoreCredit = 5,
    Loyalty = 6,
    OnCredit = 7        // udhaar: added to the customer's balance
}

public enum ShiftStatus
{
    Open = 0,
    Closed = 1
}

public enum CashMovementType
{
    CashIn = 0,
    CashOut = 1,
    BankDrop = 2
}

public enum LedgerEntryType
{
    OpeningBalance = 0,
    CreditSale = 1,
    PaymentReceived = 2,
    Return = 3,
    Adjustment = 4,
    StoreCreditIssued = 5,
    StoreCreditUsed = 6
}

public enum LoyaltyTransactionType
{
    Earn = 0,
    Redeem = 1,
    Reverse = 2,
    Expire = 3,
    Adjust = 4
}

public enum ReturnDisposition
{
    Sellable = 0,
    Damaged = 1,
    Quarantine = 2
}

public enum RefundMethod
{
    Original = 0,
    Cash = 1,
    Card = 2,
    MobileWallet = 3,
    StoreCredit = 4,
    OnCredit = 5   // reduce the customer's credit balance
}

public enum PromotionType
{
    PercentOff = 0,       // % off matching items
    BuyXGetYFree = 1,     // buy X of an item, get Y free
    AmountOffBill = 2     // fixed amount off when subtotal >= minimum
}

public enum DiscountType
{
    Percent = 0,
    Fixed = 1
}

public enum StockMovementType
{
    Opening = 0,
    Sale = 1,
    SaleVoid = 2,
    Return = 3,
    Adjustment = 4,
    PurchaseReceipt = 5,
    TransferOut = 6,
    TransferIn = 7,
    Damage = 8,
    PurchaseReturn = 9,
    CountVariance = 10
}

public enum DocumentType
{
    Sale = 0,
    Return = 1,
    PurchaseOrder = 2,
    GoodsReceipt = 3,
    PurchaseReturn = 4,
    Transfer = 5,
    StockCount = 6,
    Adjustment = 7
}
