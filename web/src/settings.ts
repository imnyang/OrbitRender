export const resolutions = [
  { label: "720p", width: "1280", height: "720" },
  { label: "1080p", width: "1920", height: "1080" },
  { label: "1440p", width: "2560", height: "1440" },
  { label: "4K", width: "3840", height: "2160" },
];

export const defaultSettings = {
  resolution: "1080p",
  width: "1920",
  height: "1080",
  fps: "60",
  audioCodec: "auto",
};

export function validSize(value: string) {
  return (
    /^\d+$/.test(value) &&
    Number.isSafeInteger(Number(value)) &&
    Number(value) > 0
  );
}

export function validFps(value: string) {
  return validSize(value) && Number(value) <= 240;
}
