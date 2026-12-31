FROM mcr.microsoft.com/devcontainers/base:bookworm

# Shared with .github/workflows/copilot-setup-steps.yml.
COPY apt-packages.txt /tmp/apt-packages.txt
RUN apt-get update \
    && xargs apt-get install -y --no-install-recommends < /tmp/apt-packages.txt \
    && rm -rf /var/lib/apt/lists/* /tmp/apt-packages.txt

ENV GH_CONFIG_DIR=/home/vscode/.local/share/notaro/gh \
    CLAUDE_CONFIG_DIR=/home/vscode/.local/share/notaro/claude \
    NUGET_PACKAGES=/home/vscode/.cache/notaro/nuget \
    DENO_DIR=/home/vscode/.cache/notaro/deno \
    npm_config_cache=/home/vscode/.cache/notaro/npm \
    TF_PLUGIN_CACHE_DIR=/home/vscode/.cache/notaro/terraform \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1

RUN install -d -o vscode -g vscode /home/vscode/.local /home/vscode/.local/share /home/vscode/.cache \
    && install -d -o vscode -g vscode -m 700 /home/vscode/.local/share/notaro \
    && install -d -o vscode -g vscode /home/vscode/.cache/notaro
COPY bin/ /opt/notaro/bin/
RUN chmod 755 /opt/notaro/bin/* \
    && git config --system credential.https://github.com.helper '' \
    && git config --system --add credential.https://github.com.helper '!/opt/notaro/bin/git-credential-github'
