output "web_url" {
  value = "https://${azurerm_linux_web_app.web.default_hostname}"
}

output "api_url" {
  value = "https://${azurerm_linux_web_app.api.default_hostname}"
}

output "resource_group" {
  value = azurerm_resource_group.main.name
}

# Read with: terraform output -raw seed_admin_password
output "seed_admin_password" {
  value     = random_password.seed_admin.result
  sensitive = true
}

output "seed_operator_password" {
  value     = random_password.seed_operator.result
  sensitive = true
}
