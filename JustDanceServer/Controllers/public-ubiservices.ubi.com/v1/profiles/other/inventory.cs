using JustDanceServer.Services;

using Microsoft.AspNetCore.Mvc;

namespace JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.profiles.other;

[ApiController]
[Route("v1/profiles/{guid:guid}/inventory")]
public class Inventory(ILockerItemsService lockerItemsService, TimeProvider timeProvider) : ControllerBase
{
    [HttpGet(Name = "GetInventory")]
    public IActionResult GetInventory([FromRoute] Guid guid)
    {
        InventoryResponse inventoryResponse = new()
        {
            Items = [.. lockerItemsService.LockerItemIds.Select(itemId => new Item
            {
                ItemId = itemId,
                Quantity = 1,
                LastModified = timeProvider.GetUtcNow().UtcDateTime - TimeSpan.FromDays(1),
            })]
        };

        return Ok(inventoryResponse);
    }
}

public class InventoryResponse
{
    public List<Item> Items { get; set; } = [];
}

public class Item
{
    public Guid ItemId { get; set; }
    public int Quantity { get; set; }
    public DateTime? ExpirationDate { get; set; } = null;
    public DateTime LastModified { get; set; }
    public string? ExpirationDetails { get; set; } = null;
}
