import { useState } from "preact/hooks";
import type { CSSProperties } from "react";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { RadioGroup, RadioGroupItem } from "@/components/ui/radio-group";
import {
  Select,
  SelectContent,
  SelectGroup,
  SelectItem,
  SelectLabel,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import {
  Sidebar,
  SidebarContent,
  SidebarGroup,
  SidebarGroupContent,
  SidebarGroupLabel,
  SidebarHeader,
  SidebarProvider,
  SidebarTrigger,
} from "@/components/ui/sidebar";
import {
  defaultSettings,
  resolutions as resolution,
  validFps,
  validSize,
} from "./settings";

export function App() {
  const [selectedResolution, setSelectedResolution] = useState(
    defaultSettings.resolution,
  );
  const [width, setWidth] = useState(defaultSettings.width);
  const [height, setHeight] = useState(defaultSettings.height);
  const [fps, setFps] = useState(defaultSettings.fps);
  const [audioCodec, setAudioCodec] = useState(defaultSettings.audioCodec);

  function chooseResolution(value: string | null) {
    if (!value) return;
    setSelectedResolution(value);
    const preset = resolution.find((item) => item.label === value);
    if (preset) {
      setWidth(preset.width);
      setHeight(preset.height);
    }
  }

  return (
    <SidebarProvider
      className="overlay-root"
      style={
        {
          "--sidebar-width": "20rem",
          "--sidebar-width-mobile": "20rem",
        } as CSSProperties
      }
    >
      <Sidebar aria-label="렌더링 설정">
        <SidebarHeader className="flex flex-row items-center p-4">
          <img
            src={`${import.meta.env.BASE_URL}logo.svg`}
            alt=""
            width={24}
            height={24}
          />
          <span>OrbitRender</span>
          <SidebarTrigger className="ml-auto md:hidden" />
        </SidebarHeader>
        <SidebarContent>
          <SidebarGroup>
            <SidebarGroupLabel>Resolution</SidebarGroupLabel>
            <SidebarGroupContent className="w-full pl-1">
              <div className="flex flex-col gap-2">
                <Select
                  value={selectedResolution}
                  onValueChange={chooseResolution}
                >
                  <SelectTrigger className="w-full" aria-label="해상도">
                    <SelectValue placeholder="Select Resolution" />
                  </SelectTrigger>
                  <SelectContent alignItemWithTrigger={false}>
                    <SelectGroup>
                      <SelectLabel>출력 해상도</SelectLabel>
                      {resolution.map((item) => (
                        <SelectItem key={item.label} value={item.label}>
                          {item.label}
                        </SelectItem>
                      ))}
                    </SelectGroup>
                    <SelectGroup>
                      <SelectItem key="Custom" value="Custom">
                        Custom
                      </SelectItem>
                    </SelectGroup>
                  </SelectContent>
                </Select>
                {selectedResolution === "Custom" && (
                  <div className="flex flex-row items-center gap-4">
                    <div className="min-w-0 flex-1 space-y-2">
                      <Label htmlFor="output-width">너비</Label>
                      <Input
                        id="output-width"
                        type="number"
                        min={1}
                        step={1}
                        placeholder="1920"
                        onInput={(e) => setWidth(e.currentTarget.value)}
                        value={width}
                        aria-invalid={!validSize(width)}
                      />
                    </div>
                    <span aria-hidden="true">×</span>
                    <div className="min-w-0 flex-1 space-y-2">
                      <Label htmlFor="output-height">높이</Label>
                      <Input
                        id="output-height"
                        type="number"
                        min={1}
                        step={1}
                        placeholder="1080"
                        onInput={(e) => setHeight(e.currentTarget.value)}
                        value={height}
                        aria-invalid={!validSize(height)}
                      />
                    </div>
                  </div>
                )}
              </div>
            </SidebarGroupContent>
            {(!validSize(width) || !validSize(height)) && (
              <p role="alert">너비와 높이는 1 이상의 정수로 입력하세요.</p>
            )}
          </SidebarGroup>
          <SidebarGroup>
            <SidebarGroupLabel>
              <Label htmlFor="output-fps">FPS</Label>
            </SidebarGroupLabel>
            <SidebarGroupContent className="w-full pl-1">
              <Input
                id="output-fps"
                type="number"
                min={1}
                max={240}
                step={1}
                placeholder="60"
                onInput={(e) => setFps(e.currentTarget.value)}
                value={fps}
                aria-invalid={!validFps(fps)}
              />
              {!validFps(fps) && (
                <p role="alert">FPS는 1부터 240까지의 정수로 입력하세요.</p>
              )}
            </SidebarGroupContent>
          </SidebarGroup>
          <SidebarGroup>
            <SidebarGroupLabel>Audio Codec</SidebarGroupLabel>
            <SidebarGroupContent className="w-full pl-1">
              <RadioGroup
                value={audioCodec}
                onValueChange={setAudioCodec}
                aria-label="오디오 코덱"
              >
                <div className="flex items-center gap-2">
                  <RadioGroupItem value="auto" id="auto" />
                  <Label htmlFor="auto">Auto</Label>
                </div>
                <div className="flex items-center gap-2">
                  <RadioGroupItem value="aac" id="aac" />
                  <Label htmlFor="aac">AAC (320kbps)</Label>
                </div>
                <div className="flex items-center gap-2">
                  <RadioGroupItem value="opus" id="opus" />
                  <Label htmlFor="opus">Opus (160kbps)</Label>
                </div>
              </RadioGroup>
            </SidebarGroupContent>
          </SidebarGroup>
          <p className="px-4 pb-4 text-sm text-muted-foreground">
            화면 구성 미리보기입니다. 인게임 설정 연결은 아직 준비 중입니다.
          </p>
        </SidebarContent>
      </Sidebar>
      <div className="overlay-toolbar">
        <SidebarTrigger />
      </div>
      <main className="game-viewport" aria-label="게임 화면 표시 영역" />
    </SidebarProvider>
  );
}
