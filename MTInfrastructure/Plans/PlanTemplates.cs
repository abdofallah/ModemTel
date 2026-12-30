using MTCore.Entities.Phone.Plan;
using MTCore.Models.Phone.Plan;
using System.Globalization;
using System.Text.Json;

namespace MTInfrastructure.Plans
{
    public static class PlanTemplates
    {
        private const string ResourceName = "MTInfrastructure.Plans.plan-templates.json";

        public static List<PlanTemplateModel> GetTemplates(DateTime today)
        {
            using var stream = typeof(PlanTemplates).Assembly.GetManifestResourceStream(ResourceName)!;
            var templates = JsonSerializer.Deserialize<List<PlanTemplateModel>>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            foreach (var template in templates.Where(t => t.Plan.Cycle.Type == PlanCycleTypeEnum.Days))
            {
                template.Plan.Cycle.StartDate = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            return templates;
        }
    }
}
