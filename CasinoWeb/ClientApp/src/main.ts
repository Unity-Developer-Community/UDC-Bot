import { startApp } from '@/app';
import { createCasinoConnection } from '@/connection';

import '@fontsource-variable/pixelify-sans';

import './style.css';

const root = document.querySelector<HTMLElement>('#app');

if (root)
  void startApp(root, { connection: createCasinoConnection() });
