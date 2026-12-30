import { useCallback, useState } from 'react';
import { FlatList, Pressable, StyleSheet, Text, useWindowDimensions, View } from 'react-native';
import type { Client } from '../api';
import { plural } from '../text';
import { color, font } from '../theme';
import { Button, Field, Loading, Note, Picture, Title, useLoad } from '../ui';

type Props = {
  client: Client;
  planned: string[];
  query: string;
  onQuery: (query: string) => void;
  onOpen: (id: string) => void;
  onAdd: () => void;
};

export function RecipesScreen({ client, planned, query, onQuery, onOpen, onAdd }: Props) {
  const { data, error, reload } = useLoad(useCallback(() => client.recipes(), [client]));
  const { width } = useWindowDimensions();
  const columns = width >= 700 ? 3 : 2;
  const [focused, setFocused] = useState<string | null>(null);
  const needle = query.trim().toLocaleLowerCase('uk');
  const shown = data?.filter((recipe) => recipe.name.toLocaleLowerCase('uk').includes(needle));

  return (
    <FlatList
      key={columns}
      numColumns={columns}
      data={shown}
      keyExtractor={(recipe) => recipe.id}
      contentContainerStyle={styles.list}
      columnWrapperStyle={styles.row}
      keyboardShouldPersistTaps="handled"
      ListHeaderComponent={
        <View style={{ gap: 12 }}>
          <Title kicker="Що готуємо?">Рецепти</Title>
          <Field label="Пошук" value={query} onChangeText={onQuery} placeholder="Наприклад, борщ" />
          <Button label="Додати свій рецепт" tone="plain" onPress={onAdd} />
        </View>
      }
      ListEmptyComponent={
        data ? <Note>Нічого не знайдено.</Note> : <Loading error={error} reload={reload} />
      }
      renderItem={({ item }) => (
        <Pressable
          accessibilityRole="button"
          accessibilityLabel={item.isOwn ? `${item.name}, мій` : item.name}
          onPress={() => onOpen(item.id)}
          onHoverIn={() => setFocused(item.id)}
          onHoverOut={() => setFocused(null)}
          style={[styles.card, { maxWidth: `${100 / columns - 2}%` }, focused === item.id && styles.lifted]}
        >
          <Picture uri={item.imageUrl} name={item.name} height={120} />
          {planned.includes(item.id) ? <Text style={styles.badge}>У плані</Text> : null}
          <View style={styles.caption}>
            <Text style={styles.name}>{item.name}</Text>
            <Text style={styles.count}>
              {item.isOwn ? <Text style={styles.own}>Мій · </Text> : null}
              {plural(item.ingredientCount, 'інгредієнт', 'інгредієнти', 'інгредієнтів')}
            </Text>
          </View>
        </Pressable>
      )}
    />
  );
}

const styles = StyleSheet.create({
  list: { padding: 16, gap: 14, width: '100%', maxWidth: 820, alignSelf: 'center' },
  row: { gap: 14 },
  card: {
    flex: 1,
    backgroundColor: color.card,
    borderWidth: 2,
    borderColor: color.ink,
    borderRadius: 16,
    overflow: 'hidden',
  },
  lifted: { transform: [{ translateY: -3 }], boxShadow: `0px 4px 0px ${color.ink}` },
  badge: {
    position: 'absolute',
    top: 8,
    left: 8,
    fontFamily: font.strong,
    fontSize: 12,
    color: color.ink,
    backgroundColor: color.yolk,
    borderWidth: 2,
    borderColor: color.ink,
    borderRadius: 8,
    paddingHorizontal: 8,
    paddingVertical: 2,
    transform: [{ rotate: '-4deg' }],
  },
  caption: { padding: 10, gap: 4 },
  name: { fontFamily: font.strong, fontSize: 16, lineHeight: 21, color: color.ink },
  count: { fontFamily: font.body, fontSize: 13, color: color.muted },
  own: { fontFamily: font.strong, color: color.beet },
});
