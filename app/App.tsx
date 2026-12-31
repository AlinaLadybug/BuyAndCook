import { Onest_400Regular } from '@expo-google-fonts/onest/400Regular';
import { Onest_600SemiBold } from '@expo-google-fonts/onest/600SemiBold';
import { Unbounded_700Bold } from '@expo-google-fonts/unbounded/700Bold';
import { useFonts } from 'expo-font';
import { StatusBar } from 'expo-status-bar';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { AccessibilityInfo, BackHandler, KeyboardAvoidingView, Platform, Pressable, StyleSheet, Text, View } from 'react-native';
import { SafeAreaProvider, SafeAreaView } from 'react-native-safe-area-context';
import { createClient, type Client, type Ingredient } from './src/api';
import { API_URL } from './src/config';
import { draftAfterSignIn, emptyDraft, isBlank, type Draft } from './src/draft';
import { AccountScreen } from './src/screens/AccountScreen';
import { AddRecipeScreen } from './src/screens/AddRecipeScreen';
import { AuthScreen } from './src/screens/AuthScreen';
import { RecipeScreen } from './src/screens/RecipeScreen';
import { RecipesScreen } from './src/screens/RecipesScreen';
import { ShoppingScreen } from './src/screens/ShoppingScreen';
import { clearTicks, loadTicks, saveTicks, tokenStore } from './src/storage';
import { color, font } from './src/theme';
import { planGate, presentTicks } from './src/ticks';
import { useLoad } from './src/ui';

const tabs = [
  ['recipes', 'Рецепти'],
  ['list', 'Список'],
  ['account', 'Акаунт'],
] as const;
type Tab = (typeof tabs)[number][0];

const waking = 'Сервер прокидається… Це може тривати до хвилини.';

export default function App() {
  const [fontsLoaded, fontError] = useFonts({ Onest_400Regular, Onest_600SemiBold, Unbounded_700Bold });
  const [signedIn, setSignedIn] = useState<boolean>();
  const [slow, setSlow] = useState(false);
  // The open form of an own recipe. Here, not in Main: it must outlive a refused session.
  const [draft, setDraft] = useState<Draft | null>(null);
  // Whose session this is, or was last.
  const account = useRef<string>(undefined);
  const client = useMemo(
    () =>
      createClient({
        baseUrl: API_URL,
        store: tokenStore,
        onSlow: setSlow,
        onLoggedOut: () => setSignedIn(false),
      }),
    [],
  );

  useEffect(() => {
    tokenStore.get().then(
      (tokens) => {
        account.current = tokens?.email;
        setSignedIn(!!tokens);
      },
      () => setSignedIn(false),
    );
  }, []);

  useEffect(() => {
    // Not a live region: VoiceOver has none, and TalkBack can miss one that mounts with its text.
    if (slow && Platform.OS !== 'web') AccessibilityInfo.announceForAccessibilityWithOptions(waking, { queue: true });
  }, [slow]);

  if ((!fontsLoaded && !fontError) || signedIn === undefined) return null;

  return (
    <SafeAreaProvider>
      <SafeAreaView style={styles.app}>
        <StatusBar style="dark" />
        {/* For the web: the region stays, empty and without height, so that the text appears inside it. */}
        <View aria-live={Platform.OS === 'web' ? 'polite' : undefined}>
          {slow ? <Text style={styles.waking}>{waking}</Text> : null}
        </View>
        <KeyboardAvoidingView style={styles.fill} behavior={Platform.OS === 'web' ? undefined : 'padding'}>
          {signedIn ? (
            <Main client={client} draft={draft} setDraft={setDraft} />
          ) : (
            <AuthScreen
              client={client}
              onDone={(email) => {
                setDraft(draftAfterSignIn(draft, account.current, email));
                account.current = email;
                setSignedIn(true);
              }}
            />
          )}
        </KeyboardAvoidingView>
      </SafeAreaView>
    </SafeAreaProvider>
  );
}

type MainProps = { client: Client; draft: Draft | null; setDraft: (draft: Draft | null) => void };

function Main({ client, draft, setDraft }: MainProps) {
  const [tab, setTab] = useState<Tab>('recipes');
  const [recipeId, setRecipeId] = useState<string | null>(null);
  const [query, setQuery] = useState('');
  const plan = useLoad(useCallback(() => client.plan(), [client]));
  const [changed, setChanged] = useState<string[]>();
  const planned = changed ?? plan.data;
  // A recipe is being saved or deleted.
  const [busy, setBusy] = useState(false);
  // Where to go once the person agrees to lose the typed recipe.
  const [leaving, setLeaving] = useState<(() => void) | null>(null);
  const dirty = !!draft && !isBlank(draft);

  function closeForm() {
    setDraft(null);
    setLeaving(null);
  }

  /** Every way off a screen goes through here. */
  function go(to: () => void) {
    if (busy) return;
    if (dirty) return setLeaving(() => to);
    closeForm();
    to();
  }

  const toRecipes = () => {
    setRecipeId(null);
    setTab('recipes');
  };

  // Closing or reloading the browser tab asks too.
  useEffect(() => {
    if (Platform.OS !== 'web' || !dirty) return;
    const warn = (event: BeforeUnloadEvent) => event.preventDefault();
    addEventListener('beforeunload', warn);
    return () => removeEventListener('beforeunload', warn);
  }, [dirty]);

  // Ticks belong to the signed-in user; Main unmounts on every sign-out.
  const signedOut = useRef(false);
  useEffect(
    () => () => {
      signedOut.current = true;
      void clearTicks();
    },
    [],
  );

  // Held here, not on the list screen: a removal from the plan forgets ticks while the list is closed.
  const [ticks, setTicks] = useState<string[]>();
  useEffect(() => {
    loadTicks().then(setTicks, () => setTicks([]));
  }, []);
  const gate = useMemo(planGate, []);
  /** Reads the list; a trusted answer also forgets the ticks of products that left it. */
  const loadList = useCallback(async (): Promise<Ingredient[]> => {
    const { data, settled } = await gate.read(() => client.shoppingList());
    // A late answer must not write the ticks back after a sign-out.
    if (settled && !signedOut.current) {
      setTicks((current) => {
        const next = current && presentTicks(current, data);
        if (next && next !== current) void saveTicks(next);
        return next;
      });
    }
    return data;
  }, [client, gate]);
  // A failure changes nothing: the next read of the list forgets them.
  const forgetStaleTicks = () => void loadList().catch(() => {});

  useEffect(() => {
    const back = BackHandler.addEventListener('hardwareBackPress', () => {
      if (!draft && !recipeId && tab === 'recipes') return false;
      if (leaving) setLeaving(null);
      else go(toRecipes);
      return true;
    });
    return () => back.remove();
  });

  async function toggle(id: string, add: boolean) {
    await gate.change(() => (add ? client.addToPlan(id) : client.removeFromPlan(id)));
    if (!add) forgetStaleTicks();
    setChanged((current) => {
      const others = (current ?? plan.data ?? []).filter((x) => x !== id);
      return add ? [...others, id] : others;
    });
  }

  return (
    <View style={styles.fill}>
      <View style={styles.fill}>
        {tab === 'account' ? (
          <AccountScreen client={client} />
        ) : tab === 'list' ? (
          <ShoppingScreen
            load={loadList}
            ticks={ticks}
            onTicks={(next) => {
              setTicks(next);
              void saveTicks(next);
            }}
            onBrowse={() => setTab('recipes')}
          />
        ) : draft ? (
          <AddRecipeScreen
            client={client}
            draft={draft}
            onChange={setDraft}
            onBusy={(on) => {
              setBusy(on);
              if (on) setLeaving(null);
            }}
            onSaved={(id) => {
              closeForm();
              setRecipeId(id);
            }}
            onClose={() => go(toRecipes)}
            leaving={!!leaving}
            onLeave={() => {
              closeForm();
              leaving?.();
            }}
            onStay={() => setLeaving(null)}
          />
        ) : recipeId ? (
          <RecipeScreen
            key={recipeId}
            client={client}
            id={recipeId}
            inPlan={planned?.includes(recipeId)}
            planError={plan.error}
            reloadPlan={plan.reload}
            onToggle={(add) => toggle(recipeId, add)}
            onBack={() => go(() => setRecipeId(null))}
            onBusy={setBusy}
            onDeleted={() => {
              setChanged(undefined);
              plan.reload();
              forgetStaleTicks();
              setRecipeId(null);
            }}
          />
        ) : (
          <RecipesScreen
            client={client}
            planned={planned ?? []}
            query={query}
            onQuery={setQuery}
            onOpen={setRecipeId}
            onAdd={() => setDraft(emptyDraft())}
          />
        )}
      </View>
      <View style={styles.tabs} accessibilityRole="tablist">
        {tabs.map(([key, label]) => (
          <Pressable
            key={key}
            accessibilityRole="tab"
            accessibilityState={{ selected: tab === key }}
            aria-selected={tab === key}
            onPress={() =>
              go(() => {
                if (key === 'recipes' && tab === 'recipes') setRecipeId(null);
                setTab(key);
              })
            }
            style={[styles.tab, tab === key && styles.tabActive]}
          >
            <Text style={[styles.tabText, tab === key && { color: color.ink }]}>{label}</Text>
          </Pressable>
        ))}
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  app: { flex: 1, backgroundColor: color.paper },
  fill: { flex: 1 },
  waking: {
    fontFamily: font.strong,
    fontSize: 14,
    textAlign: 'center',
    color: color.ink,
    backgroundColor: color.yolk,
    padding: 10,
  },
  tabs: { flexDirection: 'row', gap: 8, padding: 10, backgroundColor: color.ink },
  tab: { flex: 1, minHeight: 44, borderRadius: 12, alignItems: 'center', justifyContent: 'center' },
  tabActive: { backgroundColor: color.yolk },
  tabText: { fontFamily: font.strong, fontSize: 14, color: color.paper },
});
