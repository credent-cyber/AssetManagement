using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AssetManagement.DataContext;
using AssetManagement.Dto.Models;
using AssetManagement.Dto.RBAC;
using AssetManagement.Server.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Server.Controllers.Api
{
    /// <summary>
    /// The reference lists every form selects from — designations, departments, skills, asset
    /// types, sub-assets. Reading them needs a login and nothing more: they hold nothing about any
    /// person, and gating them would empty the dropdowns on screens the caller may legitimately
    /// use. Changing them is configuration and gated as such.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class MasterController : ControllerBase
    {
        private readonly AppDbContext _db;

        public MasterController(AppDbContext db)
        {
            _db = db;
        }

        #region Designation Master
        [HttpGet("designations")]
        public async Task<ActionResult<List<DesignationDTO>>> GetDesignations()
        {
            return await _db.Designation.ToListAsync();
        }

        [HttpPost("designations")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<ActionResult<DesignationDTO>> SaveDesignation(DesignationDTO item)
        {
            var trimmedName = (item.Designation ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                return BadRequest("Designation name cannot be empty.");
            }

            var exists = await _db.Designation.AnyAsync(d => d.Id != item.Id && d.Designation.Trim().ToLower() == trimmedName.ToLower());
            if (exists)
            {
                return BadRequest("A designation with this name already exists.");
            }

            item.Designation = trimmedName;

            if (item.Id > 0)
            {
                var existing = await _db.Designation.FindAsync(item.Id);
                if (existing == null) return NotFound();
                existing.Designation = item.Designation;
                _db.Designation.Update(existing);
            }
            else
            {
                _db.Designation.Add(item);
            }
            await _db.SaveChangesAsync();
            return Ok(item);
        }

        [HttpDelete("designations/{id}")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<IActionResult> DeleteDesignation(int id)
        {
            var item = await _db.Designation.FindAsync(id);
            if (item == null) return NotFound();
            _db.Designation.Remove(item);
            await _db.SaveChangesAsync();
            return Ok();
        }
        #endregion

        #region Department Master
        [HttpGet("departments")]
        public async Task<ActionResult<List<Department>>> GetDepartments()
        {
            return await _db.Department.ToListAsync();
        }

        [HttpPost("departments")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<ActionResult<Department>> SaveDepartment(Department item)
        {
            var trimmedName = (item.Name ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                return BadRequest("Department name cannot be empty.");
            }

            var exists = await _db.Department.AnyAsync(d => d.Id != item.Id && d.Name.Trim().ToLower() == trimmedName.ToLower());
            if (exists)
            {
                return BadRequest("A department with this name already exists.");
            }

            item.Name = trimmedName;

            if (item.Id > 0)
            {
                var existing = await _db.Department.FindAsync(item.Id);
                if (existing == null) return NotFound();
                existing.Name = item.Name;
                _db.Department.Update(existing);
            }
            else
            {
                _db.Department.Add(item);
            }
            await _db.SaveChangesAsync();
            return Ok(item);
        }

        [HttpDelete("departments/{id}")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<IActionResult> DeleteDepartment(int id)
        {
            var item = await _db.Department.FindAsync(id);
            if (item == null) return NotFound();
            _db.Department.Remove(item);
            await _db.SaveChangesAsync();
            return Ok();
        }
        #endregion

        #region Skill Master
        [HttpGet("skills")]
        public async Task<ActionResult<List<EmployeeSkills>>> GetSkills()
        {
            return await _db.EmployeeSkills.ToListAsync();
        }

        [HttpPost("skills")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<ActionResult<EmployeeSkills>> SaveSkill(EmployeeSkills item)
        {
            var trimmedName = (item.Skill ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                return BadRequest("Skill name cannot be empty.");
            }

            var exists = await _db.EmployeeSkills.AnyAsync(d => d.Id != item.Id && d.Skill.Trim().ToLower() == trimmedName.ToLower());
            if (exists)
            {
                return BadRequest("A skill with this name already exists.");
            }

            item.Skill = trimmedName;

            if (item.Id > 0)
            {
                var existing = await _db.EmployeeSkills.FindAsync(item.Id);
                if (existing == null) return NotFound();
                existing.Skill = item.Skill;
                _db.EmployeeSkills.Update(existing);
            }
            else
            {
                _db.EmployeeSkills.Add(item);
            }
            await _db.SaveChangesAsync();
            return Ok(item);
        }

        [HttpDelete("skills/{id}")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<IActionResult> DeleteSkill(int id)
        {
            var item = await _db.EmployeeSkills.FindAsync(id);
            if (item == null) return NotFound();
            _db.EmployeeSkills.Remove(item);
            await _db.SaveChangesAsync();
            return Ok();
        }
        #endregion

        #region Asset Type Master
        [HttpGet("asset-types")]
        public async Task<ActionResult<List<AssetType>>> GetAssetTypes()
        {
            return await _db.AssetType.Include(a => a.SubAssets).ToListAsync();
        }

        [HttpPost("asset-types")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<ActionResult<AssetType>> SaveAssetType(AssetType item)
        {
            var trimmedName = (item.Name ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                return BadRequest("Asset Type name cannot be empty.");
            }

            var exists = await _db.AssetType.AnyAsync(d => d.Id != item.Id && d.Name.Trim().ToLower() == trimmedName.ToLower());
            if (exists)
            {
                return BadRequest("An asset type with this name already exists.");
            }

            item.Name = trimmedName;

            if (item.Id > 0)
            {
                var existing = await _db.AssetType.FindAsync(item.Id);
                if (existing == null) return NotFound();
                existing.Name = item.Name;
                _db.AssetType.Update(existing);
            }
            else
            {
                _db.AssetType.Add(item);
            }
            await _db.SaveChangesAsync();
            return Ok(item);
        }

        [HttpDelete("asset-types/{id}")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<IActionResult> DeleteAssetType(int id)
        {
            var item = await _db.AssetType.Include(a => a.SubAssets).FirstOrDefaultAsync(a => a.Id == id);
            if (item == null) return NotFound();
            
            // Delete related SubAssets first
            if (item.SubAssets != null && item.SubAssets.Any())
            {
                _db.SubAsset.RemoveRange(item.SubAssets);
            }
            
            _db.AssetType.Remove(item);
            await _db.SaveChangesAsync();
            return Ok();
        }
        #endregion

        #region Sub Asset Type Master
        [HttpGet("sub-assets")]
        public async Task<ActionResult<List<SubAsset>>> GetSubAssets()
        {
            return await _db.SubAsset.ToListAsync();
        }

        [HttpPost("sub-assets")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<ActionResult<SubAsset>> SaveSubAsset(SubAsset item)
        {
            var trimmedName = (item.Name ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                return BadRequest("Sub-asset name cannot be empty.");
            }
            if (item.AssetTypeId <= 0)
            {
                return BadRequest("Please select a valid parent Asset Type.");
            }

            var exists = await _db.SubAsset.AnyAsync(d => d.Id != item.Id && d.AssetTypeId == item.AssetTypeId && d.Name.Trim().ToLower() == trimmedName.ToLower());
            if (exists)
            {
                return BadRequest("A sub-asset with this name already exists under the selected asset type.");
            }

            item.Name = trimmedName;

            if (item.Id > 0)
            {
                var existing = await _db.SubAsset.FindAsync(item.Id);
                if (existing == null) return NotFound();
                existing.Name = item.Name;
                existing.AssetTypeId = item.AssetTypeId;
                existing.Number = item.Number;
                _db.SubAsset.Update(existing);
            }
            else
            {
                _db.SubAsset.Add(item);
            }
            await _db.SaveChangesAsync();
            return Ok(item);
        }

        [HttpDelete("sub-assets/{id}")]
        [RequiresPermission(Permissions.Administration.ManageSettings)]
        public async Task<IActionResult> DeleteSubAsset(int id)
        {
            var item = await _db.SubAsset.FindAsync(id);
            if (item == null) return NotFound();
            _db.SubAsset.Remove(item);
            await _db.SaveChangesAsync();
            return Ok();
        }
        #endregion
    }
}
