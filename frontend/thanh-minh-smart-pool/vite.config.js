/* global process */
import react from "@vitejs/plugin-react";
import { defineConfig, loadEnv } from "vite";

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), "");

  const backendUrl = env.BACKEND_URL || "http://localhost:5014";

  const signalrUrl = backendUrl;

  console.log("Backend URL:", backendUrl);
  console.log("SignalR URL:", signalrUrl);

  return {
    plugins: [react()],

    // Dev Server
    server: {
      host: "0.0.0.0",
      port: 5173,
      strictPort: true,
      cors: false,

      proxy: {
        "/api": {
          target: backendUrl,
          changeOrigin: true,
          secure: false,
          rewrite: (path) => path,
        },

        "/hubs": {
          target: signalrUrl,
          changeOrigin: true,
          secure: false,
          ws: true,
        },
      },
    },

    // Preview
    preview: {
      port: 5173,
      proxy: {
        "/api": {
          target: backendUrl,
          changeOrigin: true,
          secure: false,
          rewrite: (path) => path,
        },

        "/hubs": {
          target: signalrUrl,
          changeOrigin: true,
          secure: false,
          ws: true,
        },
      },
    },

    // Build
    build: {
      outDir: "dist",
      sourcemap: false,
    },
  };
});
