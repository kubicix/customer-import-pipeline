# The Migrator in Container Instances, then the Api, the Web and the Worker as container web apps on one App Service
# plan. One instance each: the Worker polls PostgreSQL for jobs, the Api counts its rate limits in memory, and the Web
# keeps its Blazor circuits and data-protection keys in memory.

locals {
  # A web app's address is <app name>.azurewebsites.net, so both are known before either app exists.
  api_name = "app-custimp-api-${local.suffix}"
  web_name = "app-custimp-web-${local.suffix}"
  api_host = "${local.api_name}.azurewebsites.net"
  web_host = "${local.web_name}.azurewebsites.net"

  # App Service resolves "@Microsoft.KeyVault(...)" settings with the identity in key_vault_reference_identity_id;
  # the app sees the value, the site configuration keeps only the vault address.
  vault_reference = {
    for name in keys(local.secret_values) :
    name => "@Microsoft.KeyVault(SecretUri=${azurerm_key_vault.main.vault_uri}secrets/${name}/)"
  }

  # Every web app: the container listens on 8080 (the aspnet image's default) and keeps nothing on App Service's own
  # /home share; uploads live on the Azure Files mount.
  common_app_settings = {
    WEBSITES_PORT                       = "8080"
    WEBSITES_ENABLE_APP_SERVICE_STORAGE = "false"
  }
}

# --- Migrator -----------------------------------------------------------------------------------------------------

# Runs once (restart policy Never) and stops. A new image tag replaces the container group, so the migration runs
# again; a finished group costs nothing. Container Instances has no Key Vault references, so the values come in as
# secure environment variables, which Azure does not show back.
resource "azurerm_container_group" "migrator" {
  name                = "ci-custimp-migrator"
  resource_group_name = azurerm_resource_group.main.name
  location            = azurerm_resource_group.main.location
  os_type             = "Linux"
  restart_policy      = "Never"
  ip_address_type     = "None"
  tags                = local.tags

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.apps.id]
  }

  image_registry_credential {
    server                    = local.registry_server
    user_assigned_identity_id = azurerm_user_assigned_identity.apps.id
  }

  container {
    name   = "migrator"
    image  = "${local.registry_server}/${local.image_names["migrator"]}"
    cpu    = 0.5
    memory = 1

    secure_environment_variables = {
      ConnectionStrings__Postgres = local.secret_values["postgres-connection"]
      Seed__AdminPassword         = random_password.seed_admin.result
      Seed__OperatorPassword      = random_password.seed_operator.result
    }
  }

  depends_on = [
    terraform_data.images,
    azurerm_postgresql_flexible_server_database.main,
    azurerm_postgresql_flexible_server_firewall_rule.azure_services,
  ]
}

# The schema must exist before the Api and the Worker start, as `depends_on: migrator` does in docker-compose.yml.
# The group's state turns Succeeded when the container exits with 0; a failed run never does, so the wait times out
# and the apply stops (its log: az container logs -g <group> -n ci-custimp-migrator).
resource "terraform_data" "migrate" {
  triggers_replace = [azurerm_container_group.migrator.id, var.image_tag]

  provisioner "local-exec" {
    command = "az resource wait --ids ${azurerm_container_group.migrator.id} --custom \"properties.instanceView.state=='Succeeded'\" --interval 10 --timeout 900 --only-show-errors"
  }
}

# --- App Service plan ---------------------------------------------------------------------------------------------

resource "azurerm_service_plan" "main" {
  name                = "asp-custimp"
  resource_group_name = azurerm_resource_group.main.name
  location            = var.app_location
  os_type             = "Linux"
  sku_name            = var.plan_sku
  worker_count        = 1
  tags                = local.tags
}

# --- Worker -------------------------------------------------------------------------------------------------------

# The Worker has no public use for HTTP; it answers /health/live only because App Service restarts a container that
# answers nothing on its port. Always On keeps it running with no traffic.
resource "azurerm_linux_web_app" "worker" {
  name                            = "app-custimp-worker-${local.suffix}"
  resource_group_name             = azurerm_resource_group.main.name
  location                        = var.app_location
  service_plan_id                 = azurerm_service_plan.main.id
  https_only                      = true
  key_vault_reference_identity_id = azurerm_user_assigned_identity.apps.id
  tags                            = local.tags

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.apps.id]
  }

  site_config {
    always_on                                     = true
    ftps_state                                    = "Disabled"
    health_check_path                             = "/health/live"
    health_check_eviction_time_in_min             = 10
    container_registry_use_managed_identity       = true
    container_registry_managed_identity_client_id = azurerm_user_assigned_identity.apps.client_id

    application_stack {
      docker_registry_url = "https://${local.registry_server}"
      docker_image_name   = local.image_names["worker"]
    }
  }

  app_settings = merge(local.common_app_settings, {
    ConnectionStrings__Postgres = local.vault_reference["postgres-connection"]
    Import__StoragePath         = local.uploads_path
  })

  storage_account {
    name         = "uploads"
    type         = "AzureFiles"
    account_name = azurerm_storage_account.main.name
    share_name   = azurerm_storage_share.uploads.name
    access_key   = azurerm_storage_account.main.primary_access_key
    mount_path   = local.uploads_path
  }

  depends_on = [terraform_data.migrate, azapi_resource.secret]
}

# --- Api ----------------------------------------------------------------------------------------------------------

# ASPNETCORE_FORWARDEDHEADERS_ENABLED: App Service ends TLS in front of the container, so the app reads the caller's
# address and scheme from X-Forwarded-*; the login rate limit is per client address. CORS is the app's own (no
# site_config cors block, which would answer preflights before the app sees them).
resource "azurerm_linux_web_app" "api" {
  name                            = local.api_name
  resource_group_name             = azurerm_resource_group.main.name
  location                        = var.app_location
  service_plan_id                 = azurerm_service_plan.main.id
  https_only                      = true
  key_vault_reference_identity_id = azurerm_user_assigned_identity.apps.id
  tags                            = local.tags

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.apps.id]
  }

  site_config {
    always_on                                     = true
    ftps_state                                    = "Disabled"
    health_check_path                             = "/health/live"
    health_check_eviction_time_in_min             = 10
    container_registry_use_managed_identity       = true
    container_registry_managed_identity_client_id = azurerm_user_assigned_identity.apps.client_id

    application_stack {
      docker_registry_url = "https://${local.registry_server}"
      docker_image_name   = local.image_names["api"]
    }
  }

  app_settings = merge(local.common_app_settings, {
    ConnectionStrings__Postgres         = local.vault_reference["postgres-connection"]
    Jwt__SigningKey                     = local.vault_reference["jwt-signing-key"]
    Api__ExposeDocs                     = "false"
    Cors__AllowedOrigins__0             = "https://${local.web_host}"
    Import__StoragePath                 = local.uploads_path
    ASPNETCORE_FORWARDEDHEADERS_ENABLED = "true"
  })

  storage_account {
    name         = "uploads"
    type         = "AzureFiles"
    account_name = azurerm_storage_account.main.name
    share_name   = azurerm_storage_share.uploads.name
    access_key   = azurerm_storage_account.main.primary_access_key
    mount_path   = local.uploads_path
  }

  depends_on = [terraform_data.migrate, azapi_resource.secret]
}

# --- Web ----------------------------------------------------------------------------------------------------------

# The browser uploads to and downloads from the Api directly, so both URLs are the Api's public address. Blazor
# Server keeps a WebSocket per tab; session affinity keeps a tab on its instance.
resource "azurerm_linux_web_app" "web" {
  name                    = local.web_name
  resource_group_name     = azurerm_resource_group.main.name
  location                = var.app_location
  service_plan_id         = azurerm_service_plan.main.id
  https_only              = true
  client_affinity_enabled = true
  tags                    = local.tags

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.apps.id]
  }

  site_config {
    always_on                                     = true
    ftps_state                                    = "Disabled"
    websockets_enabled                            = true
    health_check_path                             = "/health/live"
    health_check_eviction_time_in_min             = 10
    container_registry_use_managed_identity       = true
    container_registry_managed_identity_client_id = azurerm_user_assigned_identity.apps.client_id

    application_stack {
      docker_registry_url = "https://${local.registry_server}"
      docker_image_name   = local.image_names["web"]
    }
  }

  app_settings = merge(local.common_app_settings, {
    Api__InternalBaseUrl                = "https://${local.api_host}"
    Api__PublicBaseUrl                  = "https://${local.api_host}"
    ASPNETCORE_FORWARDEDHEADERS_ENABLED = "true"
  })

  depends_on = [terraform_data.images]
}
