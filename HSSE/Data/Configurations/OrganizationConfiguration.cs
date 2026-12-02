using HSSE.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HSSE.Data.Configurations;

internal sealed class DepartmentConfiguration : IEntityTypeConfiguration<Department>
{
    public void Configure(EntityTypeBuilder<Department> builder)
    {
        builder.ToTable("Departments");
        builder.Property(d => d.Code).HasMaxLength(10).IsRequired();
        builder.Property(d => d.Name).HasMaxLength(120).IsRequired();
        builder.Property(d => d.Color).HasMaxLength(7).IsRequired();
        builder.Property(d => d.Icon).HasMaxLength(40).IsRequired();
        builder.HasIndex(d => d.Code).IsUnique();
    }
}

internal sealed class JobFunctionConfiguration : IEntityTypeConfiguration<JobFunction>
{
    public void Configure(EntityTypeBuilder<JobFunction> builder)
    {
        builder.ToTable("JobFunctions");
        builder.Property(f => f.Name).HasMaxLength(120).IsRequired();
        builder.HasIndex(f => f.Name).IsUnique();
    }
}

internal sealed class ApplicationUserConfiguration : IEntityTypeConfiguration<ApplicationUser>
{
    public void Configure(EntityTypeBuilder<ApplicationUser> builder)
    {
        builder.Property(u => u.EmployeeNumber).HasMaxLength(20).IsRequired();
        builder.Property(u => u.FirstName).HasMaxLength(80).IsRequired();
        builder.Property(u => u.LastName).HasMaxLength(80).IsRequired();
        builder.Property(u => u.AvatarUrl).HasMaxLength(400);
        builder.Property(u => u.SignaturePinHash).HasMaxLength(200);
        builder.Property(u => u.ThemePreference).HasMaxLength(8).IsRequired();
        builder.HasIndex(u => u.EmployeeNumber).IsUnique();
        builder.HasIndex(u => u.DepartmentId);
        builder.Ignore(u => u.FullName);

        builder.HasOne(u => u.Department).WithMany(d => d.Members)
            .HasForeignKey(u => u.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(u => u.JobFunction).WithMany()
            .HasForeignKey(u => u.JobFunctionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(u => u.Manager).WithMany()
            .HasForeignKey(u => u.ManagerId).OnDelete(DeleteBehavior.Restrict);
    }
}
