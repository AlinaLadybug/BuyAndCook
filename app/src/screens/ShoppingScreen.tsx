import { useCallback, useEffect, useState } from 'react';
import { Pressable, ScrollView, StyleSheet, Text, View } from 'react-native';
import type { Client, Ingredient } from '../api';
import { loadTicks, saveTicks } from '../storage';
import { listAmount } from '../servings';
import { plural } from '../text';
import { color, font } from '../theme';
import { Button, Loading, Note, Title, useLoad } from '../ui';

// The amount is part of the key: a bigger amount needs buying again.
const keyOf = (item: Ingredient) => JSON.stringify([item.name, item.unit, item.quantity]);

export function ShoppingScreen({ client, onBrowse }: { client: Client; onBrowse: () => void }) {
  const { data, error, reload } = useLoad(useCallback(() => client.shoppingList(), [client]));
  const [ticks, setTicks] = useState<string[]>();

  useEffect(() => {
    loadTicks().then(setTicks, () => setTicks([]));
  }, []);

  function toggle(key: string) {
    const next = ticks!.includes(key) ? ticks!.filter((t) => t !== key) : [...ticks!, key];
    setTicks(next);
    void saveTicks(next);
  }

  const left = data && ticks ? data.filter((item) => !ticks.includes(keyOf(item))).length : 0;

  return (
    <ScrollView contentContainerStyle={styles.page}>
      <Title kicker="Чек">Список покупок</Title>
      {!data || !ticks ? (
        <Loading error={error} reload={reload} />
      ) : !data.length ? (
        <>
          <Note>Список порожній. Додайте рецепти в план.</Note>
          <Button label="До рецептів" onPress={onBrowse} />
        </>
      ) : (
        <>
          <View style={styles.receipt}>
            <Text style={styles.total}>
              {left ? `Залишилось: ${plural(left, 'позиція', 'позиції', 'позицій')}` : 'Усе куплено!'}
            </Text>
            {data.map((item) => {
              const key = keyOf(item);
              const done = ticks.includes(key);
              return (
                <Pressable
                  key={key}
                  accessibilityRole="checkbox"
                  accessibilityState={{ checked: done }}
                  aria-checked={done}
                  onPress={() => toggle(key)}
                  style={styles.row}
                >
                  <View style={[styles.box, done && styles.boxDone]}>
                    {done ? <Text style={styles.check}>✓</Text> : null}
                  </View>
                  <Text style={[styles.name, done && styles.done]}>{item.name}</Text>
                  <Text style={[styles.amount, done && styles.done]}>{listAmount(item.quantity, item.unit)}</Text>
                </Pressable>
              );
            })}
          </View>
          <Button label="Оновити список" tone="plain" onPress={reload} />
          <Note>Позначки зберігаються лише на цьому пристрої.</Note>
        </>
      )}
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { padding: 16, gap: 14, width: '100%', maxWidth: 620, alignSelf: 'center' },
  receipt: {
    backgroundColor: color.card,
    borderWidth: 2,
    borderColor: color.ink,
    borderRadius: 4,
    paddingHorizontal: 16,
    paddingVertical: 8,
    boxShadow: `4px 4px 0px ${color.line}`,
  },
  total: { fontFamily: font.strong, fontSize: 13, color: color.beet, paddingVertical: 8 },
  row: {
    flexDirection: 'row',
    alignItems: 'center',
    gap: 12,
    minHeight: 52,
    borderTopWidth: 1,
    borderStyle: 'dashed',
    borderColor: color.line,
  },
  box: {
    width: 24,
    height: 24,
    borderWidth: 2,
    borderColor: color.ink,
    borderRadius: 6,
    alignItems: 'center',
    justifyContent: 'center',
  },
  boxDone: { backgroundColor: color.dill, borderColor: color.dill },
  check: { color: color.card, fontSize: 15, lineHeight: 18 },
  name: { flex: 1, fontFamily: font.body, fontSize: 16, color: color.ink },
  amount: { fontFamily: font.strong, fontSize: 15, color: color.ink },
  done: { textDecorationLine: 'line-through', color: color.muted },
});
