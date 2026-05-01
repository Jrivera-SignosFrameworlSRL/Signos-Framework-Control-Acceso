using System.ComponentModel.DataAnnotations;

namespace SenseFace.Web.Models;

public class EmployeeFormModel
{
    [Required(ErrorMessage = "El PIN es obligatorio.")]
    [StringLength(20, ErrorMessage = "Máximo 20 caracteres.")]
    public string ZkUserId { get; set; } = string.Empty;

    [Required(ErrorMessage = "El nombre es obligatorio.")]
    [StringLength(120)]
    public string Name { get; set; } = string.Empty;

    [StringLength(80)]
    public string? Department { get; set; }

    [Range(0, 14)]
    public int Privilege { get; set; } = 0;

    public bool IsActive { get; set; } = true;
}

public class DeviceFormModel
{
    [Required(ErrorMessage = "El nombre es obligatorio.")]
    [StringLength(100)]
    public string Name { get; set; } = string.Empty;

    [Required(ErrorMessage = "La IP es obligatoria.")]
    [RegularExpression(@"^(\d{1,3}\.){3}\d{1,3}$", ErrorMessage = "IP inválida.")]
    public string IpAddress { get; set; } = string.Empty;

    [Range(1, 65535)]
    public int Port { get; set; } = 4370;

    [Required(ErrorMessage = "El número de serie es obligatorio.")]
    [StringLength(50)]
    public string SerialNumber { get; set; } = string.Empty;
}
