using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace Simplic.OxS.Server.Controller
{
    /// <summary>
    /// Takes <c>GET /schema/entities</c> off a host without dynamic entities: the route is not
    /// mapped and is in no OpenAPI document, so the API of a service that has none is what it
    /// was before the package had the route.
    /// </summary>
    internal sealed class WithoutDynamicEntitiesRoute : IApplicationModelConvention
    {
        /// <inheritdoc/>
        public void Apply(ApplicationModel application)
        {
            foreach (var controller in application.Controllers.Where(controller => controller.ControllerType == typeof(SchemaController)))
            {
                foreach (var action in controller.Actions.Where(action => action.ActionMethod.Name == nameof(SchemaController.GetEntitiesAsync)).ToList())
                    controller.Actions.Remove(action);
            }
        }
    }
}
