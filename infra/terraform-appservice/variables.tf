# Two regions, because no single one had everything this subscription needed:
# - location (UK South): PostgreSQL B1ms, registry, vault, storage, the Migrator. Sweden Central had no B1ms capacity
#   (RegionalAllocationFailed) and West Europe refused every resource ("not accepting new customers").
# - app_location (Sweden Central): the App Service plan and its three apps. UK South enforces an App Service limit of
#   0 on every SKU even though the Quota API reports 30, and refuses a request to change it.
# The apps reach the database across regions (TLS, tens of milliseconds); one region is the better layout when a
# region offers both.
variable "location" {
  description = "Azure region of the database, registry, vault, storage and the Migrator."
  type        = string
  default     = "uksouth"
}

variable "app_location" {
  description = "Azure region of the App Service plan and the three web apps."
  type        = string
  default     = "swedencentral"
}

variable "resource_group_name" {
  type    = string
  default = "rg-custimp-appservice"
}

# B2 (2 vCPU, 3.5 GB): one plan runs the Api, the Web and the Worker. B1 has 1 vCPU for three .NET processes; P0v3
# costs about 2.5 times as much for 1 vCPU.
variable "plan_sku" {
  type    = string
  default = "B2"
}

variable "image_tag" {
  description = "Tag of the four images; the deployment builds and pushes them under this tag. Use the short commit id."
  type        = string
}
