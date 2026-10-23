import { defineConfig } from "vitest/config";

// 只有纯逻辑 / DOM 行为有单元测试（编辑器、api 的头处理、媒体字段）；jsdom 只给这些测试用。
export default defineConfig({
  test: {
    include: ["src/**/*.test.ts"],
    environment: "jsdom",
  },
});
