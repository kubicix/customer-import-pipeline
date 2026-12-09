# The Migrator job and the three container apps. One replica each: the Worker polls PostgreSQL for jobs, the Api
# counts its rate limits in memory, and the Web keeps its Blazor circuits and data-protection keys in memory.

locals {
  # A public app's address is <app name>.<environment domain>, so both are known before either app exists.
  api_host = "ca-tf-api.${data.azurerm_container_app_environment.shared.default_domain}"
  web_host = "ca-tf-web.${data.azurerm_container_app_environment.shared.default_domain}"

  vault_secret_url = { for name in keys(local.secret_values) : name => "${azurerm_key_vault.main.vault_uri}secrets/${name}" }
}

# --- Migrator -----------------------------------------------------------------------------------------------------

resource "azurerm_container_app_job" "migrator" {
  name                         = "caj-tf-migrator"
  resource_group_name          = azurerm_resource_group.main.name
  location                     = azurerm_resource_group.main.location
  container_app_environment_id = data.azurerm_container_app_environment.shared.id
  # The shared environment uses workload profiles; Azure puts every app on "Consumption".
  workload_profile_name      = "Consumption"
  replica_timeout_in_seconds = 600
  replica_retry_limit        = 0
  tags                       = local.tags

  manual_trigger_config {
    parallelism              = 1
    replica_completion_count = 1
  }

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.apps.id]
  }

  registry {
    server   = local.registry_server
    identity = azurerm_user_assigned_identity.apps.id
  }

  dynamic "secret" {
    for_each = ["postgres-connection", "seed-admin-password", "seed-operator-password"]
    content {
      name                = secret.value
      identity            = azurerm_user_assigned_identity.apps.id
      key_vault_secret_id = local.vault_secret_url[secret.value]
    }
  }

  template {
    container {
      name   = "app"
      image  = local.images["migrator"]
      cpu    = 0.25
      memory = "0.5Gi"

      env {
        name        = "ConnectionStrings__Postgres"
        secret_name = "postgres-connection"
      }
      env {
        name        = "Seed__AdminPassword"
        secret_name = "seed-admin-password"
      }
      env {
        name        = "Seed__OperatorPassword"
        secret_name = "seed-operator-password"
      }
    }
  }

  depends_on = [terraform_data.images, azapi_resource.secret, azurerm_postgresql_flexible_server_database.main]
}

# The schema must exist before the Api and the Worker start, as `depends_on: migrator` does in docker-compose.yml.
resource "terraform_data" "migrate" {
  triggers_replace = [var.image_tag]

  provisioner "local-exec" {
    interpreter = ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command"]
    command     = "& '${path.module}/../scripts/run-migrator.ps1' -ResourceGroup ${azurerm_resource_group.main.name} -Job ${azurerm_container_app_job.migrator.name}"
  }

  depends_on = [azurerm_postgresql_flexible_server_firewall_rule.azure_services]
}

# --- Worker -------------------------------------------------------------------------------------------------------

resource "azurerm_container_app" "worker" {
  name                         = "ca-tf-worker"
  resource_group_name          = azurerm_resource_group.main.name
  container_app_environment_id = data.azurerm_container_app_environment.shared.id
  # The shared environment uses workload profiles; Azure puts every app on "Consumption".
  workload_profile_name = "Consumption"
  revision_mode         = "Single"
  tags                  = local.tags

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.apps.id]
  }

  registry {
    server   = local.registry_server
    identity = azurerm_user_assigned_identity.apps.id
  }

  secret {
    name                = "postgres-connection"
    identity            = azurerm_user_assigned_identity.apps.id
    key_vault_secret_id = local.vault_secret_url["postgres-connection"]
  }

  template {
    min_replicas = 1
    max_replicas = 1
    # Longer than the host's 30 s ShutdownTimeout, so a stopped Worker can release its job lease.
    termination_grace_period_seconds = 35

    container {
      name   = "app"
      image  = local.images["worker"]
      cpu    = 0.25
      memory = "0.5Gi"

      env {
        name        = "ConnectionStrings__Postgres"
        secret_name = "postgres-connection"
      }
      env {
        name  = "Import__StoragePath"
        value = local.uploads_path
      }

      volume_mounts {
        name = "uploads"
        path = local.uploads_path
      }
    }

    volume {
      name         = "uploads"
      storage_type = "AzureFile"
      storage_name = azurerm_container_app_environment_storage.uploads.name
    }
  }

  depends_on = [terraform_data.migrate]
}

# --- Api ----------------------------------------------------------------------------------------------------------

# ASPNETCORE_FORWARDEDHEADERS_ENABLED: the ingress ends TLS in front of the container, so the app reads the caller's
# address and scheme from X-Forwarded-*; the login rate limit is per client address.
resource "azurerm_container_app" "api" {
  name                         = "ca-tf-api"
  resource_group_name          = azurerm_resource_group.main.name
  container_app_environment_id = data.azurerm_container_app_environment.shared.id
  # The shared environment uses workload profiles; Azure puts every app on "Consumption".
  workload_profile_name = "Consumption"
  revision_mode         = "Single"
  tags                  = local.tags

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.apps.id]
  }

  registry {
    server   = local.registry_server
    identity = azurerm_user_assigned_identity.apps.id
  }

  dynamic "secret" {
    for_each = ["postgres-connection", "jwt-signing-key"]
    content {
      name                = secret.value
      identity            = azurerm_user_assigned_identity.apps.id
      key_vault_secret_id = local.vault_secret_url[secret.value]
    }
  }

  ingress {
    external_enabled           = true
    target_port                = 8080
    allow_insecure_connections = false

    traffic_weight {
      latest_revision = true
      percentage      = 100
    }
  }

  template {
    min_replicas                     = 1
    max_replicas                     = 1
    termination_grace_period_seconds = 30

    container {
      name   = "app"
      image  = local.images["api"]
      cpu    = 0.25
      memory = "0.5Gi"

      env {
        name        = "ConnectionStrings__Postgres"
        secret_name = "postgres-connection"
      }
      env {
        name        = "Jwt__SigningKey"
        secret_name = "jwt-signing-key"
      }
      env {
        name  = "Api__ExposeDocs"
        value = "false"
      }
      env {
        name  = "Cors__AllowedOrigins__0"
        value = "https://${local.web_host}"
      }
      env {
        name  = "Import__StoragePath"
        value = local.uploads_path
      }
      env {
        name  = "ASPNETCORE_FORWARDEDHEADERS_ENABLED"
        value = "true"
      }

      volume_mounts {
        name = "uploads"
        path = local.uploads_path
      }
    }

    volume {
      name         = "uploads"
      storage_type = "AzureFile"
      storage_name = azurerm_container_app_environment_storage.uploads.name
    }
  }

  depends_on = [terraform_data.migrate]
}

# --- Web ----------------------------------------------------------------------------------------------------------

# The browser uploads to and downloads from the Api directly, so both URLs are the Api's public address.
resource "azurerm_container_app" "web" {
  name                         = "ca-tf-web"
  resource_group_name          = azurerm_resource_group.main.name
  container_app_environment_id = data.azurerm_container_app_environment.shared.id
  # The shared environment uses workload profiles; Azure puts every app on "Consumption".
  workload_profile_name = "Consumption"
  revision_mode         = "Single"
  tags                  = local.tags

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.apps.id]
  }

  registry {
    server   = local.registry_server
    identity = azurerm_user_assigned_identity.apps.id
  }

  ingress {
    external_enabled           = true
    target_port                = 8080
    allow_insecure_connections = false

    traffic_weight {
      latest_revision = true
      percentage      = 100
    }
  }

  template {
    min_replicas                     = 1
    max_replicas                     = 1
    termination_grace_period_seconds = 30

    container {
      name   = "app"
      image  = local.images["web"]
      cpu    = 0.25
      memory = "0.5Gi"

      env {
        name  = "Api__InternalBaseUrl"
        value = "https://${local.api_host}"
      }
      env {
        name  = "Api__PublicBaseUrl"
        value = "https://${local.api_host}"
      }
      env {
        name  = "ASPNETCORE_FORWARDEDHEADERS_ENABLED"
        value = "true"
      }
    }
  }

  depends_on = [terraform_data.images]
}
