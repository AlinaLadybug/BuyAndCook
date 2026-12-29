import AsyncStorage from '@react-native-async-storage/async-storage';
import * as SecureStore from 'expo-secure-store';
import { Platform } from 'react-native';
import type { TokenStore } from './api';

const TOKENS = 'buyandcook.tokens';
const TICKS = 'buyandcook.ticks';
const web = Platform.OS === 'web';

export const tokenStore: TokenStore = {
  async get() {
    const raw = web ? localStorage.getItem(TOKENS) : await SecureStore.getItemAsync(TOKENS);
    return raw ? JSON.parse(raw) : null;
  },
  async set(tokens) {
    if (web) {
      if (tokens) localStorage.setItem(TOKENS, JSON.stringify(tokens));
      else localStorage.removeItem(TOKENS);
    } else if (tokens) await SecureStore.setItemAsync(TOKENS, JSON.stringify(tokens));
    else await SecureStore.deleteItemAsync(TOKENS);
  },
};

export async function loadTicks(): Promise<string[]> {
  return JSON.parse((await AsyncStorage.getItem(TICKS)) ?? '[]');
}
export const saveTicks = (ticks: string[]) => AsyncStorage.setItem(TICKS, JSON.stringify(ticks));
export const clearTicks = () => AsyncStorage.removeItem(TICKS);
