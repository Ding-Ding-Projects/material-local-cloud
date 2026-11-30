'use strict';
const {contextBridge, ipcRenderer} = require('electron');

contextBridge.exposeInMainWorld('buildTool', {
  info: () => ipcRenderer.invoke('info'),
  prepare: () => ipcRenderer.invoke('prepare'),
  run: kind => ipcRenderer.invoke('run', kind),
  cancel: () => ipcRenderer.invoke('cancel'),
  openOutput: () => ipcRenderer.invoke('open-output'),
  onLog: callback => ipcRenderer.on('log', (_event, text) => callback(text)),
  onDone: callback => ipcRenderer.on('done', (_event, result) => callback(result)),
});
