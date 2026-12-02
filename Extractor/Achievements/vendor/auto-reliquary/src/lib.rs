//! Parse network packets transmitted between the game and the server
//!
//! Packets are built up in following layers depending on the purpose of the packet:
//!
//! - Packets for connection management ([`GamePacket::Connection`])
//!     - **Ethernet/IP/UDP**, handled using [`etherparse`]
//!     - **[`ConnectionPacket`]**, containing events for connection establishment/disconnection
//! - Packets for game commands ([`GamePacket::Commands`])
//!     - **Ethernet/IP/UDP**, handled using [`etherparse`]
//!     - **KCP**, handled using [`kcp`]
//!         - The KCP header contains an extra field that needs to be removed
//!           to be compatible with the regular KCP protocol
//!     - **[`GameCommand`]**, encrypted using XOR
//!     - **Protobuf**, payload, needs to be parsed into using the types generated in [`gen::proto`]
//!
//! [`GameCommand`]s are encrypted using an XOR-key.
//! One of the first packets sent is a request for a new key from a seed.
//! That key is used for the rest of the packets.
//! This means the recording for packets needs to start before the game starts (train hyperdrive).
//!
//! ## Example
//! ```
//! use auto_reliquary::{GamePacket, GameSniffer, ConnectionPacket};
//!
//! let packets: Vec<Vec<u8>> = vec![/**/];
//!
//! let mut sniffer = GameSniffer::new();
//! for packet in packets {
//!     match sniffer.receive_packet(packet) {
//!         Some(GamePacket::Connection(ConnectionPacket::Disconnected(..))) => {
//!             println!("Disconnected!");
//!             break;
//!         }
//!         Some(GamePacket::Commands(commands)) => {
//!             for command in commands {
//!                 println!("{:?}", command);
//!             }
//!         }
//!         _ => {}
//!     }
//! }
//! ```
//!

use std::collections::HashMap;
use std::fmt;
use std::net::{IpAddr, SocketAddr};
use tracing::{info, info_span, instrument, warn};
use zeroize::Zeroizing;

use crate::connection::parse_connection_packet;
use crate::crypto::{decrypt_command, lookup_initial_key, new_key_from_seed};
// use crate::gen::protos::PlayerGetTokenScRsp;
use crate::kcp::{validate_kcp_segment, KcpSniffer};
use crate::unk_utils::{
    matches_get_quest_data_sc_rsp, matches_player_get_token_sc_rsp, Achievement,
};

pub mod gen;

mod connection;
mod crypto;
mod kcp;
mod unk_utils;

const PORTS: [u16; 2] = [23301, 23302];

/// Top-level packet sent by the game
pub enum GamePacket {
    Connection(ConnectionPacket),
    Commands(Vec<GameCommand>),
}

/// Transport identity within one GameSniffer lifetime, not account authentication.
/// No Debug implementation is provided because the flow contains IP addresses.
#[derive(Clone, Copy, PartialEq, Eq)]
pub struct SessionContext {
    pub generation: u64,
    pub flow: FlowId,
    pub observed_handshake: bool,
}

/// A batch from one direction and one KCP conversation.
/// A nonzero rejected_commands count means decoding was incomplete. Consumers
/// requiring complete observations must reject the entire observation.
pub struct CommandBatch {
    pub session: SessionContext,
    pub direction: PacketDirection,
    pub conversation_id: u32,
    pub commands: Vec<GameCommand>,
    pub rejected_commands: usize,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum PacketRejection {
    InvalidTransport,
    ConversationChanged,
}

/// Opt-in transport observations. These do not prove a successful login,
/// authenticated account, current protocol framing, or a complete inventory.
/// Malformed outer network packets and foreign flows still return None.
pub enum ObservedPacket {
    Connection {
        session: SessionContext,
        packet: ConnectionPacket,
    },
    Commands(CommandBatch),
    Rejected {
        session: SessionContext,
        direction: PacketDirection,
        reason: PacketRejection,
    },
}

impl ObservedPacket {
    fn into_legacy(self) -> Option<GamePacket> {
        match self {
            Self::Connection { packet, .. } => Some(GamePacket::Connection(packet)),
            Self::Commands(batch) => Some(GamePacket::Commands(batch.commands)),
            Self::Rejected { .. } => None,
        }
    }
}

/// Packet for connection management
pub enum ConnectionPacket {
    HandshakeRequested(FlowId, PacketDirection),
    Disconnected(FlowId, PacketDirection),
    HandshakeEstablished(FlowId, PacketDirection),
    SegmentData(FlowId, PacketDirection, Vec<u8>),
}

impl ConnectionPacket {
    fn flow(&self) -> FlowId {
        match self {
            Self::HandshakeRequested(flow, _)
            | Self::Disconnected(flow, _)
            | Self::HandshakeEstablished(flow, _)
            | Self::SegmentData(flow, ..) => *flow,
        }
    }
}

/// Game command header.
///
/// Contains the type of the command in `command_id`
/// and the data encoded in protobuf in `proto_data`
///
/// ## Bit Layout
/// | Bit indices     |  Type |  Name |
/// | - | - | - |
/// |   0..4      |  `u32`  |  Header (magic constant) |
/// |   0..6      |  `u16`  |  command_id |
/// |   6..8      |  `u16`  |  header_len (unsure) |
/// |   8..12     |  `u32`  |  data_len |
/// |  12..12+data_len |  variable  |  proto_data |
/// | data_len..data_len+4  |  `u32`  |  Tail (magic constant) |
#[derive(Clone)]
pub struct GameCommand {
    pub command_id: u16,
    #[allow(unused)]
    pub header_len: u16,
    #[allow(unused)]
    pub data_len: u32,
    #[allow(unused)]
    pub proto_header: Zeroizing<Vec<u8>>,
    pub proto_data: Zeroizing<Vec<u8>>,
}

impl GameCommand {
    const HEADER_LEN: usize = 12;
    const TAIL_LEN: usize = 4;

    #[instrument(skip(bytes), fields(len = bytes.len()))]
    pub fn try_new(bytes: Vec<u8>) -> Option<Self> {
        let bytes = Zeroizing::new(bytes);
        let header_overhead = Self::HEADER_LEN + Self::TAIL_LEN;
        if bytes.len() < header_overhead {
            warn!(len = bytes.len(), "game command header incomplete");
            return None;
        }

        // skip header magic const
        let command_id = u16::from_be_bytes(bytes[4..6].try_into().unwrap());
        let header_len = u16::from_be_bytes(bytes[6..8].try_into().unwrap());
        let data_len = u32::from_be_bytes(bytes[8..12].try_into().unwrap());

        let data_start = Self::HEADER_LEN.checked_add(header_len as usize)?;
        let data_end = data_start.checked_add(data_len as usize)?;

        if data_end.checked_add(Self::TAIL_LEN) != Some(bytes.len()) {
            warn!(len = bytes.len(), "game command frame length invalid");
            return None;
        }

        let proto_header = Zeroizing::new(bytes[12..data_start].to_vec());
        let proto_data = Zeroizing::new(bytes[data_start..data_end].to_vec());
        Some(GameCommand {
            command_id,
            header_len,
            data_len,
            proto_header,
            proto_data,
        })
    }

    pub fn parse_proto<T: protobuf::Message>(&self) -> protobuf::Result<T> {
        T::parse_from_bytes(&self.proto_data)
    }
}

#[cfg(test)]
mod tests {
    use super::{connection::parse_connection_packet, GameCommand};
    use super::{
        ConnectionPacket, FlowState, GamePacket, GameSniffer, Key, PacketDirection, PORTS,
    };
    use etherparse::PacketBuilder;

    #[test]
    fn game_command_frame_boundaries() {
        let valid = vec![0; GameCommand::HEADER_LEN + GameCommand::TAIL_LEN];

        assert!(GameCommand::try_new(valid.clone()).is_some());
        for end in 0..valid.len() {
            assert!(GameCommand::try_new(valid[..end].to_vec()).is_none());
        }

        let mut oversized_header = valid.clone();
        oversized_header[6..8].copy_from_slice(&u16::MAX.to_be_bytes());
        assert!(GameCommand::try_new(oversized_header).is_none());

        let mut oversized_data = valid.clone();
        oversized_data[8..12].copy_from_slice(&u32::MAX.to_be_bytes());
        assert!(GameCommand::try_new(oversized_data).is_none());

        let mut trailing = valid;
        trailing.push(0);
        assert!(GameCommand::try_new(trailing).is_none());
    }

    #[test]
    fn game_command_buffers_are_zeroizing() {
        fn assert_zeroizing(_: &zeroize::Zeroizing<Vec<u8>>) {}

        let command =
            GameCommand::try_new(vec![0; GameCommand::HEADER_LEN + GameCommand::TAIL_LEN]).unwrap();
        assert_zeroizing(&command.proto_header);
        assert_zeroizing(&command.proto_data);
    }

    fn ipv4_packet(
        source: [u8; 4],
        source_port: u16,
        destination: [u8; 4],
        destination_port: u16,
        payload: &[u8],
    ) -> Vec<u8> {
        let builder = PacketBuilder::ethernet2([0; 6], [1; 6])
            .ipv4(source, destination, 64)
            .udp(source_port, destination_port);
        let mut packet = Vec::with_capacity(builder.size(payload.len()));
        builder.write(&mut packet, payload).unwrap();
        packet
    }

    fn ipv6_packet(
        source: [u8; 16],
        source_port: u16,
        destination: [u8; 16],
        destination_port: u16,
        payload: &[u8],
    ) -> Vec<u8> {
        let builder = PacketBuilder::ethernet2([0; 6], [1; 6])
            .ipv6(source, destination, 64)
            .udp(source_port, destination_port);
        let mut packet = Vec::with_capacity(builder.size(payload.len()));
        builder.write(&mut packet, payload).unwrap();
        packet
    }

    fn kcp_segment(conv: u32) -> Vec<u8> {
        let mut segment = vec![0; 28];
        segment[..4].copy_from_slice(&conv.to_le_bytes());
        segment[8] = 82;
        segment
    }

    #[test]
    fn truncated_ipv6_extensions_never_reach_the_game_parser() {
        let mut valid = ipv6_packet([1; 16], 40000, [2; 16], PORTS[0], &0xFFu32.to_be_bytes());
        // Ethernet + IPv6, followed by one complete hop-by-hop header and UDP.
        valid[20] = 0;
        valid[18..20].copy_from_slice(&20u16.to_be_bytes());
        valid.splice(54..54, [17, 0, 0, 0, 0, 0, 0, 0]);
        assert!(parse_connection_packet(&PORTS, valid.clone()).is_some());

        for end in 54..62 {
            let mut truncated = valid[..end].to_vec();
            // Advertise the actual captured payload so the extension itself
            // must be rejected, independently of the outer IPv6 length check.
            truncated[18..20].copy_from_slice(&((end - 54) as u16).to_be_bytes());
            assert!(parse_connection_packet(&PORTS, truncated).is_none());
        }
        valid[55] = u8::MAX;
        assert!(parse_connection_packet(&PORTS, valid).is_none());
    }

    #[test]
    fn isolates_udp_flows() {
        let client = [10, 0, 0, 1];
        let server = [10, 0, 0, 2];
        let data = [0u8; 21];
        let sent =
            parse_connection_packet(&PORTS, ipv4_packet(client, 40000, server, PORTS[0], &data));
        let received =
            parse_connection_packet(&PORTS, ipv4_packet(server, PORTS[0], client, 40000, &data));
        let sent_flow = match sent {
            Some(ConnectionPacket::SegmentData(flow, PacketDirection::Sent, _)) => flow,
            _ => panic!("sent flow was not parsed"),
        };
        let received_flow = match received {
            Some(ConnectionPacket::SegmentData(flow, PacketDirection::Received, _)) => flow,
            _ => panic!("received flow was not parsed"),
        };
        assert!(sent_flow == received_flow);
        assert!(parse_connection_packet(
            &PORTS,
            ipv4_packet(client, PORTS[1], server, PORTS[0], &data),
        )
        .is_none());

        let handshake = 0xFFu32.to_be_bytes();
        let disconnect = 404u32.to_be_bytes();
        let flow_a = ipv4_packet(client, 40000, server, PORTS[0], &handshake);
        let wrong_direction = ipv4_packet(server, PORTS[0], client, 40000, &handshake);
        let flow_a_disconnect = ipv4_packet(server, PORTS[0], client, 40000, &disconnect);
        let flow_b = ipv6_packet(
            [0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1],
            40001,
            [0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 2],
            PORTS[1],
            &handshake,
        );
        let mut sniffer = GameSniffer::new();

        let mut malformed = kcp_segment(1);
        malformed[8] = 0;
        assert!(sniffer
            .receive_packet(ipv4_packet(client, 40000, server, PORTS[0], &malformed,))
            .is_none());
        assert!(sniffer.flow == FlowState::Initial);
        assert!(sniffer.kcp_conv.is_none());
        assert!(sniffer.sent_kcp.is_none());
        assert!(sniffer.recv_kcp.is_none());
        assert!(sniffer.receive_packet(wrong_direction).is_none());
        assert!(sniffer.flow == FlowState::Initial);
        assert!(matches!(
            sniffer.receive_packet(flow_a.clone()),
            Some(GamePacket::Connection(
                ConnectionPacket::HandshakeRequested(..)
            ))
        ));
        let bound = sniffer.flow;
        sniffer.key = Some(Key::Dispatch(zeroize::Zeroizing::new(vec![1])));
        assert!(sniffer.receive_packet(flow_b.clone()).is_none());
        assert!(sniffer.flow == bound);
        assert!(sniffer.key.is_some());

        let observational = ipv4_packet(client, 40000, server, PORTS[0], &1u32.to_be_bytes());
        assert!(sniffer.receive_packet(observational).is_some());
        assert!(sniffer.key.is_some());

        assert!(sniffer.receive_packet(flow_a).is_some());
        assert!(sniffer.flow == bound);
        assert!(sniffer.key.is_none());

        let sent_conv = ipv4_packet(client, 40000, server, PORTS[0], &kcp_segment(1));
        let malformed_conv = ipv4_packet(server, PORTS[0], client, 40000, &malformed);
        let wrong_conv = ipv4_packet(server, PORTS[0], client, 40000, &kcp_segment(2));
        let matching_conv = ipv4_packet(server, PORTS[0], client, 40000, &kcp_segment(1));
        assert!(sniffer.receive_packet(sent_conv.clone()).is_some());
        assert!(sniffer.sent_kcp.is_some());
        assert!(sniffer.recv_kcp.is_none());
        assert!(sniffer.receive_packet(malformed_conv).is_none());
        assert!(sniffer.sent_kcp.is_some());
        assert!(sniffer.recv_kcp.is_none());
        assert!(sniffer.kcp_conv == Some(1));
        assert!(sniffer.receive_packet(wrong_conv).is_none());
        assert!(sniffer.sent_kcp.is_some());
        assert!(sniffer.recv_kcp.is_none());
        assert!(sniffer.kcp_conv == Some(1));
        assert!(sniffer.receive_packet(matching_conv).is_some());
        assert!(sniffer.recv_kcp.is_some());

        assert!(sniffer.receive_packet(flow_a_disconnect).is_some());
        assert!(sniffer.flow == FlowState::Closed);
        assert!(sniffer.sent_kcp.is_none());
        assert!(sniffer.recv_kcp.is_none());
        assert!(sniffer.kcp_conv.is_none());
        assert!(sniffer.receive_packet(sent_conv).is_none());
        assert!(sniffer.flow == FlowState::Closed);
        assert!(sniffer.receive_packet(flow_b).is_some());
        assert!(matches!(sniffer.flow, FlowState::Bound(_)));
        assert!(parse_connection_packet(&PORTS, vec![0; 13]).is_none());
    }
}

impl fmt::Debug for GameCommand {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("GameCommand")
            .field("command_id", &self.command_id)
            .field("header_len", &self.header_len)
            .field("data_len", &self.data_len)
            .finish()
    }
}

#[derive(Debug, Clone, Copy, Hash, PartialEq, Eq)]
pub enum PacketDirection {
    Sent,
    Received,
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub struct FlowId {
    client: SocketAddr,
    server: SocketAddr,
}

impl FlowId {
    fn new(client_ip: IpAddr, client_port: u16, server_ip: IpAddr, server_port: u16) -> Self {
        Self {
            client: SocketAddr::new(client_ip, client_port),
            server: SocketAddr::new(server_ip, server_port),
        }
    }
}

pub enum Key {
    Dispatch(Zeroizing<Vec<u8>>),
    Session(Zeroizing<Vec<u8>>),
}

#[derive(Clone, Copy, Default, PartialEq, Eq)]
enum FlowState {
    #[default]
    Initial,
    Bound(FlowId),
    Closed,
}

#[derive(Default)]
pub struct GameSniffer {
    flow: FlowState,
    generation: u64,
    observed_handshake: bool,
    kcp_conv: Option<u32>,
    sent_kcp: Option<KcpSniffer>,
    recv_kcp: Option<KcpSniffer>,
    key: Option<Key>,
    initial_keys: HashMap<u32, Zeroizing<Vec<u8>>>,
}

impl GameSniffer {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn set_initial_keys(mut self, initial_keys: HashMap<u32, Vec<u8>>) -> Self {
        self.initial_keys = initial_keys
            .into_iter()
            .map(|(version, key)| (version, Zeroizing::new(key)))
            .collect();
        self
    }

    fn reset_session(&mut self) {
        self.observed_handshake = false;
        self.recv_kcp = None;
        self.sent_kcp = None;
        self.key = None;
        self.kcp_conv = None;
    }

    /// Compatibility path for the existing achievement reader. Inventory
    /// observers must use receive_packet_with_context and qualify its results.
    pub fn receive_packet(&mut self, bytes: Vec<u8>) -> Option<GamePacket> {
        self.receive_packet_with_context(bytes)?.into_legacy()
    }

    /// Preserve direction, flow, reconnect generation and decoding failures.
    /// Generations are local to this sniffer; retain the enclosing capture's
    /// identity separately. This method does not authenticate a game account.
    #[instrument(skip_all, fields(len = bytes.len()))]
    pub fn receive_packet_with_context(&mut self, bytes: Vec<u8>) -> Option<ObservedPacket> {
        let packet = parse_connection_packet(&PORTS, bytes)?;
        let flow = packet.flow();
        match self.flow {
            FlowState::Initial => match packet {
                ConnectionPacket::HandshakeRequested(_, PacketDirection::Sent) => {
                    self.begin_session(flow, true)?;
                    Some(self.connection_observation(flow, packet))
                }
                ConnectionPacket::SegmentData(_, direction, kcp_seg) => {
                    // Invalid first packets must not bind a flow or generation.
                    let (conversation_id, commands, rejected_commands) =
                        self.receive_kcp_segment(direction, &kcp_seg).ok()?;
                    self.advance_generation()?;
                    self.observed_handshake = false;
                    self.flow = FlowState::Bound(flow);
                    Some(ObservedPacket::Commands(CommandBatch {
                        session: self.session_context(flow),
                        direction,
                        conversation_id,
                        commands,
                        rejected_commands,
                    }))
                }
                _ => None,
            },
            FlowState::Bound(bound) if bound != flow => None,
            FlowState::Bound(_) => match packet {
                ConnectionPacket::HandshakeRequested(_, PacketDirection::Sent) => {
                    info!("handshake requested, resetting state");
                    self.begin_session(flow, true)?;
                    Some(self.connection_observation(flow, packet))
                }
                ConnectionPacket::Disconnected(..) => {
                    let observation = self.connection_observation(flow, packet);
                    self.reset_session();
                    self.flow = FlowState::Closed;
                    Some(observation)
                }
                ConnectionPacket::HandshakeEstablished(..) => {
                    Some(self.connection_observation(flow, packet))
                }
                ConnectionPacket::SegmentData(_, direction, kcp_seg) => {
                    let session = self.session_context(flow);
                    Some(match self.receive_kcp_segment(direction, &kcp_seg) {
                        Ok((conversation_id, commands, rejected_commands)) => {
                            ObservedPacket::Commands(CommandBatch {
                                session,
                                direction,
                                conversation_id,
                                commands,
                                rejected_commands,
                            })
                        }
                        Err(reason) => ObservedPacket::Rejected {
                            session,
                            direction,
                            reason,
                        },
                    })
                }
                ConnectionPacket::HandshakeRequested(..) => None,
            },
            FlowState::Closed => match packet {
                ConnectionPacket::HandshakeRequested(_, PacketDirection::Sent) => {
                    self.begin_session(flow, true)?;
                    Some(self.connection_observation(flow, packet))
                }
                _ => None,
            },
        }
    }

    fn advance_generation(&mut self) -> Option<()> {
        match self.generation.checked_add(1) {
            Some(generation) => {
                self.generation = generation;
                Some(())
            }
            None => {
                self.reset_session();
                self.flow = FlowState::Closed;
                None
            }
        }
    }

    fn begin_session(&mut self, flow: FlowId, observed_handshake: bool) -> Option<()> {
        self.reset_session();
        self.advance_generation()?;
        self.observed_handshake = observed_handshake;
        self.flow = FlowState::Bound(flow);
        Some(())
    }

    fn session_context(&self, flow: FlowId) -> SessionContext {
        SessionContext {
            generation: self.generation,
            flow,
            observed_handshake: self.observed_handshake,
        }
    }

    fn connection_observation(&self, flow: FlowId, packet: ConnectionPacket) -> ObservedPacket {
        ObservedPacket::Connection {
            session: self.session_context(flow),
            packet,
        }
    }

    fn receive_kcp_segment(
        &mut self,
        direction: PacketDirection,
        kcp_seg: &[u8],
    ) -> Result<(u32, Vec<GameCommand>, usize), PacketRejection> {
        let segment = validate_kcp_segment(kcp_seg).ok_or(PacketRejection::InvalidTransport)?;
        let conv = segment.conv_id;
        match self.kcp_conv {
            Some(expected) if expected != conv => return Err(PacketRejection::ConversationChanged),
            _ => {}
        }

        let packets = {
            let kcp = match direction {
                PacketDirection::Sent => &mut self.sent_kcp,
                PacketDirection::Received => &mut self.recv_kcp,
            };
            match kcp {
                Some(kcp) => kcp
                    .receive_segments(&segment)
                    .ok_or(PacketRejection::InvalidTransport)?,
                None => {
                    let (candidate, packets) =
                        KcpSniffer::try_new(&segment).ok_or(PacketRejection::InvalidTransport)?;
                    *kcp = Some(candidate);
                    packets
                }
            }
        };
        self.kcp_conv = Some(conv);
        let mut commands = Vec::new();
        let mut rejected_commands = 0;
        for data in packets {
            match self.receive_command(data) {
                Some(command) => commands.push(command),
                None => rejected_commands += 1,
            }
        }
        Ok((conv, commands, rejected_commands))
    }

    #[instrument(skip_all, fields(len = data.len()))]
    fn receive_command(&mut self, mut data: Vec<u8>) -> Option<GameCommand> {
        let key = match &self.key {
            Some(k) => k,
            None => {
                let initial_key = lookup_initial_key(&self.initial_keys, &data)?;
                self.key = Some(Key::Dispatch(initial_key));
                self.key.as_ref()?
            }
        };
        let key_bytes = match key {
            Key::Dispatch(k) | Key::Session(k) => k,
        };

        decrypt_command(key_bytes, &mut data);

        let command = GameCommand::try_new(data)?;

        let span = info_span!("command", ?command);
        let _enter = span.enter();

        info!("received");

        // if !matches!(
        //     command.command_id,
        //     command_id::PLAYER_GET_TOKEN_SC_RSP | command_id::GET_QUEST_DATA_SC_RSP
        // ) {
        //     return None;
        // }

        if let Some(Key::Dispatch(_)) = self.key {
            if let Some(seed) = matches_player_get_token_sc_rsp(&command.proto_data) {
                self.key = Some(Key::Session(new_key_from_seed(*seed)));
            }
        }

        Some(command)
    }
}

pub fn matches_achievement_packet(game_command: &GameCommand) -> Option<Vec<Achievement>> {
    matches_get_quest_data_sc_rsp(&game_command.proto_data)
}

#[cfg(test)]
mod context_tests;
