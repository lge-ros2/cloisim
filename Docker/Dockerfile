FROM ubuntu:24.04

# Configuration for Nvidia device capability
ENV DEBIAN_FRONTEND=noninteractive \
    NVIDIA_VISIBLE_DEVICES=all \
    NVIDIA_DRIVER_CAPABILITIES=all

ENV XDG_RUNTIME_DIR=/tmp

# Nvidia Vulkan ICD configuration
RUN mkdir -p /etc/vulkan/icd.d && \
    echo '{"file_format_version":"1.0.1","ICD":{"library_path":"libGLX_nvidia.so.0","api_version":"1.4.329"}}' \
    > /etc/vulkan/icd.d/nvidia_icd.json

RUN \
apt-get update -qq && \
apt-get upgrade -qq -y && \
apt-get install --no-install-recommends -qq -y \
 sudo libgomp1 libxi6 libglu1 libxcursor1 \
 xz-utils curl ca-certificates \
 libasound2t64 libgl1 libvulkan1 libminizip-dev ffmpeg \
 xvfb && \
rm -rf /var/lib/apt/lists/* && \
apt-get clean

# Get version info and extract simulator and remove downloaded file
RUN \
CLOISIM_RELEASE_URL=$(curl -fsSL -o /dev/null -w '%{url_effective}' https://github.com/lge-ros2/cloisim/releases/latest) && \
CLOISIM_VERSION=${CLOISIM_RELEASE_URL##*/} && \
CLOISIM_TARGETFILE=CLOiSim-linux-${CLOISIM_VERSION} && \
curl -fsSL -o "/tmp/${CLOISIM_TARGETFILE}.tar.xz" "https://github.com/lge-ros2/cloisim/releases/download/${CLOISIM_VERSION}/${CLOISIM_TARGETFILE}.tar.xz" && \
tar -xf "/tmp/${CLOISIM_TARGETFILE}.tar.xz" -C /tmp && \
rm "/tmp/${CLOISIM_TARGETFILE}.tar.xz" && \
mv "/tmp/${CLOISIM_TARGETFILE}" /opt/ && \
ln -s "/opt/${CLOISIM_TARGETFILE}" /opt/CLOiSim

ENV CLOISIM_FILES_PATH=/opt/resources/media \
    CLOISIM_MODEL_PATH=/opt/resources/models \
    CLOISIM_WORLD_PATH=/opt/resources/worlds

# final simulator location
WORKDIR /opt/CLOiSim

ENTRYPOINT ["./run.sh"]
