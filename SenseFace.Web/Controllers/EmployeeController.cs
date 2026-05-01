using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SenseFace.Domain.Entities;
using SenseFace.Infrastructure.Persistence;
using SenseFace.Web.Models;

namespace SenseFace.Web.Controllers;

public sealed class EmployeeController(AppDbContext db) : Controller
{
    public async Task<IActionResult> Index()
    {
        var employees = await db.Employees.OrderBy(e => e.Name).ToListAsync();
        return View(employees);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create([FromForm] EmployeeFormModel form, CancellationToken ct)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));

        if (await db.Employees.AnyAsync(e => e.ZkUserId == form.ZkUserId, ct))
            return BadRequest(new { error = $"El PIN '{form.ZkUserId}' ya está en uso por otro empleado." });

        var emp = new Employee
        {
            ZkUserId   = form.ZkUserId,
            Name       = form.Name,
            Department = form.Department,
            Privilege  = form.Privilege,
            IsActive   = true
        };
        db.Employees.Add(emp);
        await db.SaveChangesAsync(ct);

        return Ok(new
        {
            message  = $"Empleado creado correctamente.",
            id       = emp.Id,
            zkUserId = emp.ZkUserId
        });
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var emp = await db.Employees.FindAsync(id);
        if (emp is null) return NotFound();
        return Json(new {
            emp.Id, emp.ZkUserId, emp.Name, emp.Department, emp.Privilege, emp.IsActive
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, [FromForm] EmployeeFormModel form, CancellationToken ct)
    {
        var emp = await db.Employees.FindAsync(new object[] { id }, ct);
        if (emp is null) return NotFound();

        // ZkUserId está atado al Id y no se modifica desde la edición.
        emp.Name       = form.Name;
        emp.Department = form.Department;
        emp.Privilege  = form.Privilege;
        emp.IsActive   = form.IsActive;
        emp.UpdatedAt  = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new { message = "Empleado actualizado." });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var emp = await db.Employees.FindAsync(new object[] { id }, ct);
        if (emp is null) return NotFound();
        db.Employees.Remove(emp);
        await db.SaveChangesAsync(ct);
        return Ok(new { message = "Empleado eliminado." });
    }
}
