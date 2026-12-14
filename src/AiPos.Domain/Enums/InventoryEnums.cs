namespace AiPos.Domain.Enums;

public enum AdjustmentStatus { Draft = 0, PendingApproval = 1, Posted = 2, Rejected = 3, Cancelled = 4 }

public enum TransferStatus { Requested = 0, Dispatched = 1, Received = 2, Cancelled = 3 }

public enum StockCountType { Full = 0, Cycle = 1 }

public enum StockCountStatus { Open = 0, Submitted = 1, Posted = 2, Rejected = 3, Cancelled = 4 }

public enum PurchaseOrderStatus
{
    Draft = 0,
    PendingApproval = 1,
    Approved = 2,
    Sent = 3,
    PartiallyReceived = 4,
    Received = 5,
    Closed = 6,
    Cancelled = 7,
    Rejected = 8
}

public enum PurchaseOrderSource { Manual = 0, LowStock = 1, Ai = 2 }

public enum SupplierLedgerType
{
    OpeningBalance = 0,
    Invoice = 1,    // goods received: we owe more
    Payment = 2,    // we paid: we owe less
    Return = 3,     // goods returned: we owe less
    Adjustment = 4
}

// ------------------------------------------------------------ workflows
public enum WorkflowTrigger
{
    Created = 0,
    Updated = 1,
    Submitted = 2,     // document sent for approval (PO, adjustment, stock count)
    Completed = 3,     // sale completed, goods received...
    Completing = 4,    // before saving: "block" steps can stop the action (synchronous)
    BelowReorder = 5,  // stock fell to/below reorder level
    Schedule = 6,      // daily at a set time
    Manual = 7         // started from a button / API
}

public enum WorkflowInstanceStatus { Running = 0, WaitingApproval = 1, Completed = 2, Rejected = 3, Failed = 4, Cancelled = 5 }

public enum ApprovalStatus { Pending = 0, Approved = 1, Rejected = 2, Cancelled = 3 }

public enum NotificationChannel { InApp = 0, Sms = 1, WhatsApp = 2, Email = 3 }

public enum DeliveryStatus { Pending = 0, Sent = 1, Failed = 2, NotConfigured = 3 }
