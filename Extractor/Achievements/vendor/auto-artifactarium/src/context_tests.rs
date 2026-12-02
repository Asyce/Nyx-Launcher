//! Synthetic transport regressions; no account or current-game capture proof.
use super::*;
use etherparse::PacketBuilder;

const KCP_HEADER_BYTES: usize = 32;
const COMMAND_HEADER_BYTES: usize = 10;
const COMMAND_TAIL_BYTES: usize = 2;
const COMMAND_ID_OFFSET: usize = 2;

fn packet(direction: PacketDirection, client_port: u16, payload: &[u8]) -> Vec<u8> {
    let client = [10, 0, 0, 1];
    let server = [10, 0, 0, 2];
    let (source, source_port, destination, destination_port) = match direction {
        PacketDirection::Sent => (client, client_port, server, PORTS[0]),
        PacketDirection::Received => (server, PORTS[0], client, client_port),
    };
    let builder = PacketBuilder::ethernet2([0; 6], [1; 6])
        .ipv4(source, destination, 64)
        .udp(source_port, destination_port);
    let mut bytes = Vec::new();
    builder.write(&mut bytes, payload).unwrap();
    bytes
}

fn handshake(sniffer: &mut GameSniffer, port: u16) -> SessionContext {
    match sniffer.receive_packet_with_context(packet(
        PacketDirection::Sent,
        port,
        &255u32.to_be_bytes(),
    )) {
        Some(ObservedPacket::Connection {
            session,
            packet: ConnectionPacket::HandshakeRequested(..),
        }) => session,
        _ => panic!("expected a handshake observation"),
    }
}

fn command(id: u16) -> Vec<u8> {
    let mut bytes = vec![0; COMMAND_HEADER_BYTES + COMMAND_TAIL_BYTES];
    bytes[..2].copy_from_slice(&[0x45, 0x67]);
    bytes[COMMAND_HEADER_BYTES..].copy_from_slice(&[0x89, 0xAB]);
    bytes[COMMAND_ID_OFFSET..COMMAND_ID_OFFSET + 2].copy_from_slice(&id.to_be_bytes());
    bytes
}

fn segment(conv: u32, sequence: u32, fragment: u8, body: &[u8]) -> Vec<u8> {
    let mut bytes = vec![0; KCP_HEADER_BYTES];
    bytes[..4].copy_from_slice(&conv.to_le_bytes());
    bytes[8] = 81;
    bytes[9] = fragment;
    bytes[10..12].copy_from_slice(&1024u16.to_le_bytes());
    bytes[16..20].copy_from_slice(&sequence.to_le_bytes());
    bytes[24..28].copy_from_slice(&(body.len() as u32).to_le_bytes());
    bytes.extend_from_slice(body);
    bytes
}

fn acknowledge(conv: u32) -> Vec<u8> {
    let mut bytes = segment(conv, 0, 0, &[]);
    bytes[8] = 82;
    bytes
}

fn batch(sniffer: &mut GameSniffer, direction: PacketDirection, payload: &[u8]) -> CommandBatch {
    match sniffer.receive_packet_with_context(packet(direction, 40000, payload)) {
        Some(ObservedPacket::Commands(batch)) => batch,
        _ => panic!("expected a command batch"),
    }
}

fn rejection(
    sniffer: &mut GameSniffer,
    direction: PacketDirection,
    payload: &[u8],
) -> (SessionContext, PacketRejection) {
    match sniffer.receive_packet_with_context(packet(direction, 40000, payload)) {
        Some(ObservedPacket::Rejected {
            session,
            direction: actual_direction,
            reason,
        }) => {
            assert_eq!(actual_direction, direction);
            (session, reason)
        }
        _ => panic!("expected a rejection observation"),
    }
}

fn synthetic_key(sniffer: &mut GameSniffer) {
    // XOR with zero keeps the synthetic frames readable; no live keys are used.
    sniffer.key = Some(Key::Session(Zeroizing::new(vec![0])));
}

#[test]
fn normalized_flow_keeps_both_directions_and_conversation() {
    let mut sniffer = GameSniffer::new();
    let session = handshake(&mut sniffer, 40000);
    assert_eq!(session.generation, 1);
    assert!(session.observed_handshake);
    synthetic_key(&mut sniffer);
    for (direction, id) in [
        (PacketDirection::Sent, 101),
        (PacketDirection::Received, 202),
    ] {
        let observed = batch(&mut sniffer, direction, &segment(7, 0, 0, &command(id)));
        assert!(observed.session == session);
        assert_eq!(observed.direction, direction);
        assert_eq!(observed.conversation_id, 7);
        assert_eq!(observed.commands.len(), 1);
        assert_eq!(observed.commands[0].command_id, id);
        assert_eq!(observed.rejected_commands, 0);
    }
}

#[test]
fn midstream_capture_is_distinct_from_a_new_handshake() {
    let mut sniffer = GameSniffer::new();
    let initial = batch(&mut sniffer, PacketDirection::Received, &acknowledge(7));
    assert_eq!(initial.session.generation, 1);
    assert!(!initial.session.observed_handshake);
    assert!(initial.commands.is_empty());
    let restarted = handshake(&mut sniffer, 40000);
    assert!(restarted.flow == initial.session.flow);
    assert_eq!(restarted.generation, 2);
    assert!(restarted.observed_handshake);
    assert!(sniffer.kcp_conv.is_none());
}

#[test]
fn invalid_first_packets_never_bind_a_generation() {
    let mut sniffer = GameSniffer::new();
    let mut malformed = acknowledge(7);
    malformed[8] = 0;
    for bytes in [
        packet(PacketDirection::Sent, 40000, &malformed),
        packet(PacketDirection::Received, 40000, &255u32.to_be_bytes()),
        vec![0; 13],
    ] {
        assert!(sniffer.receive_packet_with_context(bytes).is_none());
        assert_eq!(sniffer.generation, 0);
        assert!(sniffer.flow == FlowState::Initial);
        assert!(sniffer.kcp_conv.is_none());
    }
    assert_eq!(handshake(&mut sniffer, 40000).generation, 1);
}

#[test]
fn reconnect_resets_keys_and_reassembly_even_on_the_same_flow() {
    let mut sniffer = GameSniffer::new();
    let first = handshake(&mut sniffer, 40000);
    synthetic_key(&mut sniffer);
    let partial = batch(
        &mut sniffer,
        PacketDirection::Received,
        &segment(7, 0, 1, &command(101)),
    );
    assert!(partial.commands.is_empty());
    let second = handshake(&mut sniffer, 40000);
    assert!(first.flow == second.flow);
    assert!(first != second);
    assert_eq!(second.generation, first.generation + 1);
    assert!(sniffer.key.is_none());
    assert!(sniffer.sent_kcp.is_none());
    assert!(sniffer.recv_kcp.is_none());
    synthetic_key(&mut sniffer);
    let fresh = batch(
        &mut sniffer,
        PacketDirection::Received,
        &segment(8, 0, 0, &command(202)),
    );
    assert!(fresh.session == second);
    assert_eq!(fresh.commands.len(), 1);
    assert_eq!(fresh.commands[0].command_id, 202);
}

#[test]
fn foreign_flow_cannot_replace_the_active_session() {
    let mut sniffer = GameSniffer::new();
    let session = handshake(&mut sniffer, 40000);
    synthetic_key(&mut sniffer);
    for payload in [
        &255u32.to_be_bytes()[..],
        &404u32.to_be_bytes()[..],
        &acknowledge(8),
    ] {
        for direction in [PacketDirection::Sent, PacketDirection::Received] {
            assert!(sniffer
                .receive_packet_with_context(packet(direction, 40001, payload))
                .is_none());
        }
    }
    assert!(sniffer.key.is_some());
    let observed = batch(
        &mut sniffer,
        PacketDirection::Received,
        &segment(7, 0, 0, &command(101)),
    );
    assert!(observed.session == session);
    assert_eq!(observed.commands.len(), 1);
}

#[test]
fn bound_transport_failures_are_visible_without_rebinding() {
    let mut sniffer = GameSniffer::new();
    let session = handshake(&mut sniffer, 40000);
    batch(&mut sniffer, PacketDirection::Sent, &acknowledge(7));
    let mut malformed = acknowledge(7);
    malformed[8] = 0;
    for (payload, expected) in [
        (malformed, PacketRejection::InvalidTransport),
        (acknowledge(8), PacketRejection::ConversationChanged),
    ] {
        let (actual, reason) = rejection(&mut sniffer, PacketDirection::Received, &payload);
        assert!(actual == session);
        assert_eq!(reason, expected);
        assert_eq!(sniffer.kcp_conv, Some(7));
        assert!(sniffer.recv_kcp.is_none());
    }
    assert!(batch(&mut sniffer, PacketDirection::Received, &acknowledge(7)).session == session);
}

#[test]
fn disconnect_reports_the_closing_session_and_requires_a_new_handshake() {
    let mut sniffer = GameSniffer::new();
    let session = handshake(&mut sniffer, 40000);
    synthetic_key(&mut sniffer);
    batch(&mut sniffer, PacketDirection::Received, &acknowledge(7));
    match sniffer.receive_packet_with_context(packet(
        PacketDirection::Received,
        40000,
        &404u32.to_be_bytes(),
    )) {
        Some(ObservedPacket::Connection {
            session: closed,
            packet: ConnectionPacket::Disconnected(..),
        }) => assert!(closed == session),
        _ => panic!("expected a disconnect observation"),
    }
    assert!(sniffer.key.is_none());
    assert!(sniffer.kcp_conv.is_none());
    assert!(!sniffer.observed_handshake);
    assert!(sniffer
        .receive_packet_with_context(packet(PacketDirection::Received, 40000, &acknowledge(7)))
        .is_none());
    let next = handshake(&mut sniffer, 40001);
    assert!(next.flow != session.flow);
    assert_eq!(next.generation, session.generation + 1);
}

#[test]
fn fragmented_and_retransmitted_commands_are_not_double_counted() {
    let mut sniffer = GameSniffer::new();
    let session = handshake(&mut sniffer, 40000);
    synthetic_key(&mut sniffer);
    let body = command(101);
    let split = body.len() / 2;
    let first = segment(7, 0, 1, &body[..split]);
    let last = segment(7, 1, 0, &body[split..]);
    for payload in [&first, &first] {
        let observed = batch(&mut sniffer, PacketDirection::Received, payload);
        assert!(observed.session == session);
        assert!(observed.commands.is_empty());
        assert_eq!(observed.rejected_commands, 0);
    }
    let complete = batch(&mut sniffer, PacketDirection::Received, &last);
    assert_eq!(complete.commands.len(), 1);
    assert_eq!(complete.commands[0].command_id, 101);
    let replayed = batch(&mut sniffer, PacketDirection::Received, &last);
    assert!(replayed.commands.is_empty());
    assert_eq!(replayed.rejected_commands, 0);
}

#[test]
fn malformed_commands_are_counted_instead_of_silently_disappearing() {
    let mut sniffer = GameSniffer::new();
    handshake(&mut sniffer, 40000);
    synthetic_key(&mut sniffer);
    let mut invalid = command(202);
    invalid[COMMAND_ID_OFFSET + 2..COMMAND_ID_OFFSET + 4].copy_from_slice(&u16::MAX.to_be_bytes());
    let payload: Vec<u8> = [
        segment(7, 0, 0, &command(101)),
        segment(7, 1, 0, &invalid),
        segment(7, 2, 0, &command(303)),
    ]
    .concat();
    let observed = batch(&mut sniffer, PacketDirection::Received, &payload);
    assert_eq!(observed.rejected_commands, 1);
    assert_eq!(
        observed
            .commands
            .iter()
            .map(|command| command.command_id)
            .collect::<Vec<_>>(),
        vec![101, 303]
    );
}

#[test]
fn undecodable_commands_are_not_reported_as_empty_success() {
    let mut sniffer = GameSniffer::new();
    handshake(&mut sniffer, 40000);
    let observed = batch(
        &mut sniffer,
        PacketDirection::Received,
        &segment(7, 0, 0, &[0; 2]),
    );
    assert!(observed.commands.is_empty());
    assert_eq!(observed.rejected_commands, 1);
}

#[test]
fn exhausted_generation_clears_state_without_reusing_an_identity() {
    let mut sniffer = GameSniffer::new();
    handshake(&mut sniffer, 40000);
    synthetic_key(&mut sniffer);
    batch(&mut sniffer, PacketDirection::Received, &acknowledge(7));
    sniffer.generation = u64::MAX;
    for _ in 0..2 {
        assert!(sniffer
            .receive_packet_with_context(packet(
                PacketDirection::Sent,
                40000,
                &255u32.to_be_bytes()
            ))
            .is_none());
        assert_eq!(sniffer.generation, u64::MAX);
        assert!(sniffer.flow == FlowState::Closed);
        assert!(sniffer.key.is_none());
        assert!(sniffer.recv_kcp.is_none());
        assert!(sniffer.kcp_conv.is_none());
    }
}

#[test]
fn legacy_reader_keeps_its_packet_shapes_and_rejection_behavior() {
    let mut sniffer = GameSniffer::new();
    assert!(matches!(
        sniffer.receive_packet(packet(PacketDirection::Sent, 40000, &255u32.to_be_bytes())),
        Some(GamePacket::Connection(
            ConnectionPacket::HandshakeRequested(..)
        ))
    ));
    synthetic_key(&mut sniffer);
    let commands = match sniffer.receive_packet(packet(
        PacketDirection::Received,
        40000,
        &segment(7, 0, 0, &command(101)),
    )) {
        Some(GamePacket::Commands(commands)) => commands,
        _ => panic!("expected legacy commands"),
    };
    assert_eq!(commands.len(), 1);
    assert_eq!(commands[0].command_id, 101);
    assert!(sniffer
        .receive_packet(packet(PacketDirection::Received, 40000, &acknowledge(8)))
        .is_none());
    assert!(
        matches!(sniffer.receive_packet(packet(PacketDirection::Received, 40000, &segment(7, 1, 0, &[0; 2]))), Some(GamePacket::Commands(commands)) if commands.is_empty())
    );
}
