// Production build (ng build): the Day-17 Quotes gateway on Azure Container
// Apps. It forwards /api/* to the Week-1 Quotes API with its own Managed
// Identity token (the API accepts no other caller) plus the user's JWT.
// Public URL only, no secrets: this file ships to the browser. The browser
// never sees a Managed Identity token; only the gateway, inside Azure, has one.
export const environment = {
  apiBaseUrl: 'https://quotes-gateway-day17.wonderfulfield-cabdcb26.centralindia.azurecontainerapps.io',
};
