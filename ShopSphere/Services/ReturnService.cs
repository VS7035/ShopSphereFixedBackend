using Microsoft.EntityFrameworkCore;
using ShopSphere.Data;
using ShopSphere.DTO;
using ShopSphere.Models;

namespace ShopSphere.Services
{
    public class ReturnService : IReturnService
    {
        private readonly ApplicationDbContext _context;
        private readonly IAuditService _auditService;

        public ReturnService(ApplicationDbContext context, IAuditService auditService)
        {
            _context = context;
            _auditService = auditService;
        }

        public async Task<string> CreateReturnRequestAsync(int customerId, CreateReturnDto dto)
        {
            var order = await _context.Orders
                .FirstOrDefaultAsync(o => o.OrderID == dto.OrderID && o.CustomerID == customerId);

            if (order == null)
                return "Order not found.";

            if (order.Status != "Delivered" && order.Status != "Paid")
                return "Return allowed only for delivered or paid orders.";

            var returnRequest = new ReturnRequest
            {
                OrderID = dto.OrderID,
                Reason = dto.Reason,
                Status = "Pending",
                RequestedDate = DateTime.UtcNow
            };

            _context.ReturnRequests.Add(returnRequest);
            order.Status = "ReturnRequested";

            // Notify customer
            await _context.Notifications.AddAsync(new Notification
            {
                UserID = customerId,
                Message = $"Return request for Order #{dto.OrderID} submitted. We will process it within 2-3 business days.",
                Category = "Return",
                Status = "Unread",
                CreatedDate = DateTime.UtcNow
            });

            await _context.SaveChangesAsync();
            return "Return request submitted.";
        }

        public async Task<string> ProcessReturnAsync(int returnId, bool approve, int adminUserId)
        {
            var returnRequest = await _context.ReturnRequests
                .FirstOrDefaultAsync(r => r.ReturnID == returnId);

            if (returnRequest == null)
                return "Return request not found.";

            if (returnRequest.Status != "Pending")
                return "Return already processed.";

            var order = await _context.Orders
                .Include(o => o.OrderItems)
                .FirstOrDefaultAsync(o => o.OrderID == returnRequest.OrderID);

            if (order == null)
                return "Order not found.";

            if (approve)
            {
                returnRequest.Status = "Approved";
                order.Status = "Returned";

                // ✅ Restore inventory for each returned item
                foreach (var item in order.OrderItems)
                {
                    var inventory = await _context.Inventories
                        .FirstOrDefaultAsync(i => i.ProductID == item.ProductID);

                    if (inventory != null)
                        inventory.AvailableQuantity += item.Quantity;
                }

                var refund = new Refund
                {
                    ReturnID = returnRequest.ReturnID,
                    Amount = order.TotalAmount,
                    Status = "Processed",
                    ProcessedDate = DateTime.UtcNow
                };
                _context.Refunds.Add(refund);

                // Notify customer - approved
                await _context.Notifications.AddAsync(new Notification
                {
                    UserID = order.CustomerID,
                    Message = $"Your return for Order #{order.OrderID} has been APPROVED! Refund of ₹{order.TotalAmount} initiated.",
                    Category = "Return",
                    Status = "Unread",
                    CreatedDate = DateTime.UtcNow
                });
            }
            else
            {
                returnRequest.Status = "Rejected";
                order.Status = "Delivered";

                // Notify customer - rejected
                await _context.Notifications.AddAsync(new Notification
                {
                    UserID = order.CustomerID,
                    Message = $"Your return request for Order #{order.OrderID} has been REJECTED.",
                    Category = "Return",
                    Status = "Unread",
                    CreatedDate = DateTime.UtcNow
                });
            }

            await _context.SaveChangesAsync();

            await _auditService.LogAsync(adminUserId,
                approve ? $"Approved Return ID: {returnId}" : $"Rejected Return ID: {returnId}");

            return "Return processed.";
        }
    }
}
