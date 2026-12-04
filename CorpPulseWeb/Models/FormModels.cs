using System.ComponentModel.DataAnnotations;

namespace CorpPulseWeb.Models;

// Form (input) models are separate from the entities on purpose: the user can only post
// the fields listed here. Id, CreatedDate, Status, UnitCostAtSale and similar fields are
// set by the server, so they cannot be tampered with from the browser (over-posting).

public class CustomerForm
{
    public int? CustomerId { get; set; }

    [Required(ErrorMessage = "Firma adı zorunlu.")]
    [StringLength(150, ErrorMessage = "Firma adı en fazla 150 karakter olabilir.")]
    [Display(Name = "Firma adı")]
    public string CompanyName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Segment seçin.")]
    [RegularExpression("^(Enterprise|SME)$", ErrorMessage = "Segment Enterprise veya SME olmalı.")]
    public string Segment { get; set; } = Segments.Sme;

    [Required(ErrorMessage = "Sektör zorunlu.")]
    [StringLength(50, ErrorMessage = "Sektör en fazla 50 karakter olabilir.")]
    [Display(Name = "Sektör")]
    public string Industry { get; set; } = string.Empty;

    [Display(Name = "Aktif")]
    public bool IsActive { get; set; } = true;
}

public class ProductForm
{
    public int? ProductId { get; set; }

    [Required(ErrorMessage = "Ürün adı zorunlu.")]
    [StringLength(100, ErrorMessage = "Ürün adı en fazla 100 karakter olabilir.")]
    [Display(Name = "Ürün adı")]
    public string ProductName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Kategori zorunlu.")]
    [StringLength(50, ErrorMessage = "Kategori en fazla 50 karakter olabilir.")]
    [Display(Name = "Kategori")]
    public string Category { get; set; } = string.Empty;

    [Required(ErrorMessage = "Birim maliyet zorunlu.")]
    [Range(0, 100_000_000, ErrorMessage = "Birim maliyet 0 veya daha büyük olmalı.")]
    [Display(Name = "Birim maliyet (₺)")]
    public decimal? UnitCost { get; set; }

    [Required(ErrorMessage = "Liste fiyatı zorunlu.")]
    [Range(0, 100_000_000, ErrorMessage = "Liste fiyatı 0 veya daha büyük olmalı.")]
    [Display(Name = "Liste fiyatı (₺)")]
    public decimal? ListPrice { get; set; }
}

public class InvoiceForm
{
    [Required(ErrorMessage = "Müşteri seçin.")]
    [Display(Name = "Müşteri")]
    public int? CustomerId { get; set; }

    [Required(ErrorMessage = "Fatura tarihi zorunlu.")]
    [DataType(DataType.Date)]
    [Display(Name = "Fatura tarihi")]
    public DateTime? InvoiceDate { get; set; }

    public List<InvoiceLineForm> Lines { get; set; } = new();

    // Set when the user has seen the "this line sells below cost" warning and still wants to save.
    [Display(Name = "Maliyetin altındaki satırları onaylıyorum")]
    public bool ConfirmLoss { get; set; }
}

public class InvoiceLineForm
{
    public int? ProductId { get; set; }
    public int? Quantity { get; set; }
    public decimal? UnitPrice { get; set; }          // empty = product list price
    public decimal? DiscountPercent { get; set; }    // entered as percent (15 = %15), stored as 0.15

    public bool IsEmpty => ProductId is null && Quantity is null && UnitPrice is null && DiscountPercent is null;
}

// Drop-down data for the invoice form (also serialised to JSON for the live line calculation).
public record CustomerOption(int Id, string Name, string Segment);
public record ProductOption(int Id, string Name, decimal ListPrice, decimal UnitCost);

public class PaymentForm
{
    public int InvoiceId { get; set; }

    [Required(ErrorMessage = "Ödeme tarihi zorunlu.")]
    [DataType(DataType.Date)]
    public DateTime? PaidDate { get; set; }
}
