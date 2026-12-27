import hashlib


class GuestTransferConflict(Exception):
    pass


def records(value):
    if value is None:
        return {}
    if not isinstance(value, dict):
        raise ValueError("Expected a keyed Firebase collection")
    return value


def stored_ids(value):
    if value is None:
        return []
    if isinstance(value, dict):
        value = list(value.values())
    elif not isinstance(value, list):
        raise ValueError("Expected an ID list")
    if not all(isinstance(item, str) and item for item in value):
        raise ValueError("Expected an ID list")
    return value


def merge_customer_chats(data, target_uid, guest_uid=None):
    chats = records(data.get("chats"))
    target_chats = sorted(key for key, chat in chats.items() if records(chat).get("CustomerID") == target_uid)
    guest_chats = sorted(key for key, chat in chats.items()
                         if guest_uid is not None and records(chat).get("CustomerID") == guest_uid)
    if not guest_chats and len(target_chats) < 2:
        return
    preferred = "customer_" + hashlib.sha256(target_uid.encode()).hexdigest()
    canonical_id = preferred if preferred in target_chats or not target_chats else target_chats[0]
    if canonical_id in chats and canonical_id not in target_chats:
        raise GuestTransferConflict
    canonical = dict(chats.get(canonical_id, {}))
    messages, pins, read_positions = {}, [], []
    sources = [key for key in [canonical_id, *target_chats, *guest_chats] if key in chats]
    for chat_id in dict.fromkeys(sources):
        chat = chats[chat_id]
        opened = records(chat.get("membersLastOpened"))
        read_positions.append((opened.get(chat["CustomerID"], 0), opened.get("admin", 0)))
        id_map = {}
        for message_id, raw in records(chat.get("messages")).items():
            message = dict(records(raw))
            if guest_uid is not None and message.get("senderID") == guest_uid:
                message["senderID"] = target_uid
            new_id = message_id
            if new_id in messages:
                new_id = "merged_" + hashlib.sha256(f"{chat_id}\0{message_id}".encode()).hexdigest()
                if new_id in messages:
                    raise GuestTransferConflict
            id_map[message_id] = new_id
            messages[new_id] = {**message, "messageID": new_id, "chatID": canonical_id}
        pins.extend(id_map.get(pin, pin) for pin in stored_ids(chat.get("pinnedMessages")))
    canonical.update(CustomerID=target_uid, chatID=canonical_id, messages=messages,
                     pinnedMessages=list(dict.fromkeys(pins)),
                     membersLastOpened={target_uid: min(position[0] for position in read_positions),
                                        "admin": min(position[1] for position in read_positions)})
    chats[canonical_id] = canonical
    redirects = records(data.get("chat_redirects"))
    retired = set(sources) - {canonical_id}
    for old_id in retired:
        del chats[old_id]
        redirects[old_id] = {"CustomerID": target_uid, "chatID": canonical_id}
    for redirect in redirects.values():
        if redirect.get("chatID") in retired:
            redirect.update(CustomerID=target_uid, chatID=canonical_id)
    data["chat_redirects"] = redirects
