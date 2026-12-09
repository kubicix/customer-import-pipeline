"""Azure deployment of the customer import system.

Regenerate (needs Graphviz on PATH and `pip install diagrams`):
    python docs/diagrams/azure_architecture.py
"""

from pathlib import Path

from diagrams import Cluster, Diagram, Edge
from diagrams.azure.analytics import LogAnalyticsWorkspaces
from diagrams.azure.compute import ContainerApps
from diagrams.azure.containers import ContainerRegistries
from diagrams.azure.databases import AzureDatabasePostgresqlServer
from diagrams.azure.identity import ManagedIdentities
from diagrams.azure.other import WorkerContainerApp
from diagrams.azure.security import KeyVaults
from diagrams.azure.storage import AzureFileshares
from diagrams.custom import Custom
from diagrams.onprem.client import Users
from diagrams.onprem.iac import Terraform

HERE = Path(__file__).resolve().parent
OUT = HERE.parent / "images" / "azure-architecture"

graph = {"fontsize": "22", "pad": "0.5", "nodesep": "0.7", "ranksep": "1.0", "splines": "spline", "compound": "true"}
edge = {"fontsize": "12"}
https = {"color": "darkgreen", "penwidth": "1.6"}
data = {"color": "gray30"}
identity_edge = {"style": "dashed", "color": "steelblue"}
iac = {"style": "dotted", "color": "purple", "penwidth": "1.4"}

with Diagram(
    "Customer Import on Azure Container Apps",
    filename=str(OUT),
    outformat="png",
    show=False,
    direction="LR",
    graph_attr=graph,
    edge_attr=edge,
):
    users = Users("Browser")

    with Cluster("Infrastructure as code"):
        terraform = Terraform("Terraform")
        bicep = Custom("Bicep", str(HERE / "icons" / "bicep.png"))

    with Cluster("Resource group"):
        with Cluster("Container Apps environment"):
            web = ContainerApps("Web\nBlazor Server")
            api = ContainerApps("Api\nASP.NET Core")
            worker = WorkerContainerApp("Worker\nno ingress")
            migrator = WorkerContainerApp("Migrator\nContainer Apps Job")

        with Cluster("Data"):
            files = AzureFileshares("Azure Files\nuploaded CSVs")
            db = AzureDatabasePostgresqlServer("PostgreSQL 17\nFlexible Server")

        with Cluster("Identity, secrets, images, logs"):
            identity = ManagedIdentities("Managed identity")
            vault = KeyVaults("Key Vault")
            acr = ContainerRegistries("Container Registry")
            logs = LogAnalyticsWorkspaces("Log Analytics")

    # Main flow, left to right.
    users >> Edge(label="HTTPS", **https) >> web
    users >> Edge(headlabel="CSV upload  ", labeldistance="4", labelangle="25", **https) >> api
    web >> Edge(label="REST") >> api
    api >> Edge(label="stream to disk", **data) >> files
    api >> Edge(label="jobs, queries", **data) >> db
    files >> Edge(label="stream rows", **data) >> worker
    worker >> Edge(label="COPY batches\nSKIP LOCKED", **data) >> db
    migrator >> Edge(label="migrations", **data) >> db

    # Apps pull images and read secrets through one managed identity.
    identity >> Edge(label="AcrPull", **identity_edge) >> acr
    identity >> Edge(label="Secrets User", **identity_edge) >> vault
    acr >> Edge(style="invis") >> logs

    # IaC provisions everything in the resource group.
    terraform >> Edge(label="provisions", lhead="cluster_Resource group", **iac) >> identity
    bicep >> Edge(lhead="cluster_Resource group", **iac) >> identity
