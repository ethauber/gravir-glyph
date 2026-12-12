terraform {
  required_version = ">= 1.6"
  required_providers {
    hcloud = {
      source  = "hetznercloud/hcloud"
      version = "~> 1.48"
    }
  }
}

provider "hcloud" {}

resource "hcloud_ssh_key" "me" {
  name       = "${var.project}-key"
  public_key = file(var.ssh_public_key_path)
}

# Only 22, 80 and 443 are reachable. Postgres is NOT exposed:
# it is only reachable from the API container on the docker network.
resource "hcloud_firewall" "web" {
  name = "${var.project}-fw"

  rule {
    direction  = "in"
    protocol   = "tcp"
    port       = "22"
    source_ips = var.ssh_allowed_ips
  }

  rule {
    direction  = "in"
    protocol   = "tcp"
    port       = "80"
    source_ips = ["0.0.0.0/0", "::/0"]
  }

  rule {
    direction  = "in"
    protocol   = "tcp"
    port       = "443"
    source_ips = ["0.0.0.0/0", "::/0"]
  }
}

# Terraform knows no secrets here. The database password and session key
# are generated on the server at first boot and never leave it.
resource "hcloud_server" "app" {
  name         = var.project
  image        = "ubuntu-24.04"
  server_type  = var.server_type
  location     = var.location
  ssh_keys     = [hcloud_ssh_key.me.id]
  firewall_ids = [hcloud_firewall.web.id]

  user_data = templatefile("${path.module}/cloud-init.yaml.tftpl", {
    domain   = var.domain
    repo_url = var.repo_url
  })

  labels = {
    project = var.project
  }
}
