using ProCreateApi.Models;

namespace ProCreateApi.Data;

/// <summary>
/// Makes sure every procedure the calendar can book is a service somebody can
/// order, charge for and report on.
///
/// The Procedures board offered Ultrasound, IUI and Semen Analysis, but those
/// were names in a dropdown and nothing more. Only Semen Analysis had a
/// catalogue entry; a booked ultrasound could not become an imaging study, and
/// IUI did not exist anywhere in the catalogue at all - which also left
/// <see cref="LabImaging.LaboratoryStudies"/> naming a test that was never
/// there.
///
/// Runs before <see cref="CatalogueReconciler"/>, which gives each new service
/// its orderable test, so one startup is enough for a booking to reach the
/// Diagnostics board.
///
/// It only ever adds. A service that already exists is left exactly as it is,
/// price included, because Service Management owns it from then on.
/// </summary>
public static class ProcedureCatalogue
{
    public static void Ensure(AppDbContext db)
    {
        var added = false;

        foreach (var definition in ProcedureServices.All)
        {
            var exists = db.Products.Any(p => p.Name.ToLower() == definition.Name.ToLower());
            if (exists) continue;

            db.Products.Add(new Product
            {
                Code = definition.Code,
                Name = definition.Name,
                Category = definition.Category,
                Price = definition.DefaultPrice,
                Description = $"{definition.Name} booked from the Procedures calendar.",
                IsActive = true
            });

            added = true;
        }

        if (added) db.SaveChanges();
    }
}
